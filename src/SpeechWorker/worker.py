import base64
import ctypes
import json
import math
import msvcrt
import os
import re
import subprocess
import sys
from contextlib import suppress
from ctypes import wintypes
from bisect import bisect_right
from difflib import SequenceMatcher
from pathlib import Path
from time import monotonic, sleep

SAMPLE_RATE = 16_000
ALIGNER_IDLE_SECONDS = 10
PIPE_POLL_SECONDS = 0.025
MODEL_DIRECTORIES = {
    "qwen_asr": "Qwen3-ASR/Qwen3-ASR-1.7B",
    "fun_asr_nano": "Fun-ASR-Nano/Fun-ASR-Nano-GGUF",
    "sensevoice": "SenseVoice-Small/Sensevoice-Small-ONNX",
    "paraformer": (
        "Paraformer/speech_paraformer-large-vad-punc_asr_nat-zh-cn-16k-common-vocab8404-onnx"
    ),
    "aligner": "Qwen3-ForcedAligner/Qwen3-ForcedAligner-0.6B",
    "punctuation": (
        "Punct-CT-Transformer/sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12"
    ),
}
LANGUAGE_ALIASES = {
    "zh": "chinese",
    "en": "english",
    "ja": "japanese",
    "ko": "korean",
    "yue": "cantonese",
}
PARAFORMER_INITIALISMS = frozenset(
    """
    AI API ASR CPU CSS CSV DNS GPU GPT HDMI HTML HTTP HTTPS IDE IP IPC
    JSON LAN OCR OS PDF RAM RGB SDK SRT SSH SSD TCP TLS UI UDP URL USB UTF
    UUID VGA VPN XML
    """.split()
)
SPELLED_LETTERS = re.compile(
    r"(?<![A-Za-z0-9_])[A-Za-z](?:\s+[A-Za-z])+(?![A-Za-z0-9_])"
)


def model_file(directory, name, pattern=None):
    exact = directory / name
    if exact.is_file():
        return exact
    if pattern:
        matches = sorted(directory.glob(pattern))
        if len(matches) == 1 and matches[0].is_file():
            return matches[0]
        if len(matches) > 1:
            raise ValueError(f"Multiple files match {pattern} in {directory}")
    raise FileNotFoundError(f"Missing speech model file: {exact}")


def provider_name(value):
    provider = value.upper()
    if provider == "DIRECTML":
        provider = "DML"
    if provider not in {"CPU", "DML"}:
        raise ValueError(f"Unsupported ONNX provider: {value}")
    return provider


def actual_provider(sessions):
    return "+".join(
        dict.fromkeys(
            session.get_providers()[0]
            .removesuffix("ExecutionProvider")
            .replace("Dml", "DirectML")
            for session in sessions
        )
    )


def gguf_backend(sessions, use_gpu):
    return f"{actual_provider(sessions)} + {'Vulkan' if use_gpu else 'CPU GGUF'}"


def vulkan_available(use_gpu):
    if not use_gpu:
        return False
    from core.server.engines.llama import llama

    supports_gpu = llama.llama.llama_supports_gpu_offload
    supports_gpu.argtypes = []
    supports_gpu.restype = ctypes.c_bool
    return bool(supports_gpu())


def load_model(loader, provider, use_gpu):
    if provider == "DML":
        import onnxruntime

        if "DmlExecutionProvider" not in onnxruntime.get_available_providers():
            provider = "CPU"
    while True:
        try:
            return loader(provider, use_gpu)
        except (FileNotFoundError, ValueError):
            raise
        except Exception as error:
            description = str(error).lower()
            onnx_error = type(error).__module__.startswith("onnxruntime.")
            if provider == "DML" and (
                onnx_error or "dml" in description or "directml" in description
            ):
                print(
                    f"DirectML initialization failed, retrying on CPU: {error}",
                    file=sys.stderr,
                )
                provider = "CPU"
            elif use_gpu and (
                isinstance(error, (OSError, RuntimeError)) or "vulkan" in description
            ):
                print(
                    f"Vulkan initialization failed, retrying on CPU: {error}",
                    file=sys.stderr,
                )
                use_gpu = False
            else:
                raise


def qwen_files(directory, options, aligner=False):
    prefix = "qwen3_aligner" if aligner else "qwen3_asr"
    fields = (
        ("EncoderFrontendFile", f"{prefix}_encoder_frontend", "onnx"),
        ("EncoderBackendFile", f"{prefix}_encoder_backend", "onnx"),
        ("DecoderFile", f"{prefix}_llm", "gguf"),
    )
    defaults = (".int4", ".int4", ".q5_k") if aligner else ("", "", "")
    paths = []
    for (field, stem, extension), quant in zip(fields, defaults, strict=True):
        option = f"aligner{field}" if aligner else field[0].lower() + field[1:]
        name = options.get(option)
        if name:
            paths.append(model_file(directory, name))
        else:
            paths.append(
                model_file(
                    directory, f"{stem}{quant}.{extension}", f"{stem}*.{extension}"
                )
            )
    return paths


def enable_qwen_encoder_variants():
    from core.server.engines.qwen_asr_gguf.inference import asr
    from core.server.engines.qwen_asr_gguf.inference.encoder import QwenAudioEncoder

    class CompatibleQwenAudioEncoder(QwenAudioEncoder):
        def _run_frontend(self, mel):
            input_info = self.sess_fe.get_inputs()[0]
            if input_info.name == "mel" and input_info.shape[-1] == 128:
                # This export performs the 100-frame split and trimming inside ONNX.
                return self.sess_fe.run(None, {"mel": mel.T[None, ...]})[0]
            return super()._run_frontend(mel)

        def _run_backend(self, hidden_states):
            inputs = self.sess_be.get_inputs()
            if len(inputs) == 1 and inputs[0].name == "feat_in":
                # Its attention mask is derived from the unpadded tensor shape.
                return self.sess_be.run(None, {"feat_in": hidden_states})[0]
            return super()._run_backend(hidden_states)

    asr.QwenAudioEncoder = CompatibleQwenAudioEncoder


def create_engine(name, directory, provider, use_gpu, options):
    if name == "qwen_asr":
        from core.server.engines.qwen_asr_gguf.asr_engine import (
            ASREngineConfig,
            QwenASREngine,
        )

        frontend, backend, decoder = qwen_files(directory, options)
        enable_qwen_encoder_variants()
        engine = QwenASREngine(
            ASREngineConfig(
                model_dir=directory.as_posix(),
                encoder_frontend_fn=frontend.as_posix(),
                encoder_backend_fn=backend.as_posix(),
                llm_fn=decoder.as_posix(),
                onnx_provider=provider,
                llm_use_gpu=use_gpu,
                n_ctx=options.get("nCtx", 2048),
                chunk_size=options.get("chunkSize", 80),
                dml_pad_to=options.get("dmlPadTo", 30),
                verbose=False,
            )
        )
        encoder = engine.engine.encoder
        sessions = (encoder.sess_fe, encoder.sess_be)
    elif name == "fun_asr_nano":
        from core.server.engines.fun_asr_gguf.asr_engine import (
            ASREngineConfig,
            FunASREngine,
        )

        engine = FunASREngine(
            ASREngineConfig(
                encoder_onnx_path=model_file(
                    directory,
                    "Fun-ASR-Nano-Encoder-Adaptor.fp16.onnx",
                    "Fun-ASR-Nano-Encoder-Adaptor*.onnx",
                ).as_posix(),
                ctc_onnx_path=model_file(
                    directory, "Fun-ASR-Nano-CTC.fp16.onnx", "Fun-ASR-Nano-CTC*.onnx"
                ).as_posix(),
                decoder_gguf_path=model_file(
                    directory,
                    "Fun-ASR-Nano-Decoder.q5_k.gguf",
                    "Fun-ASR-Nano-Decoder*.gguf",
                ).as_posix(),
                tokens_path=model_file(directory, "tokens.txt").as_posix(),
                onnx_provider=provider,
                llm_use_gpu=use_gpu,
                enable_ctc=options.get("enableCtc", True),
                n_predict=options.get("nPredict", 512),
                n_threads=options.get("nThreads"),
                n_ubatch=options.get("nUbatch", 512),
                similar_threshold=options.get("similarThreshold", 0.6),
                max_hotwords=options.get("maxHotwords", 20),
                ctc_topk=options.get("ctcTopK", 20),
                dml_pad_to=options.get("dmlPadTo", 30),
                verbose=False,
            )
        )
        sessions = (engine.models.encoder.sess, engine.models.ctc_decoder.sess)
    elif name == "sensevoice":
        from core.server.engines.sensevoice_onnx.asr_engine import (
            SenseVoiceConfig,
            SenseVoiceEngine,
        )

        engine = SenseVoiceEngine(
            SenseVoiceConfig(
                encoder_path=model_file(
                    directory,
                    "SenseVoice-Encoder.fp16.onnx",
                    "SenseVoice-Encoder*.onnx",
                ).as_posix(),
                decoder_path=model_file(
                    directory, "SenseVoice-CTC.fp16.onnx", "SenseVoice-CTC*.onnx"
                ).as_posix(),
                tokenizer_path=model_file(directory, "tokenizer.bpe.model").as_posix(),
                onnx_provider=provider,
                top_k=options.get("topK", 8),
                dml_pad_to=options.get("dmlPadTo", 30),
            )
        )
        sessions = (engine.engine.encoder.session, engine.engine.decoder.session)
    else:
        from core.server.engines.paraformer_onnx.asr_engine import (
            ParaformerConfig,
            ParaformerEngine,
        )

        engine = ParaformerEngine(
            ParaformerConfig(
                paraformer=model_file(
                    directory, "model.onnx", "model*.onnx"
                ).as_posix(),
                tokens=model_file(directory, "tokens.txt").as_posix(),
                num_threads=options.get("numThreads", 4),
            )
        )
        return engine, "CPU"

    backend = (
        gguf_backend(sessions, use_gpu)
        if name in {"qwen_asr", "fun_asr_nano"}
        else actual_provider(sessions)
    )
    return engine, backend


def create_aligner(directory, provider, use_gpu, options):
    from core.server.engines.force_aligner_gguf.align_engine import (
        AlignerConfig,
        QwenForceAligner,
    )

    frontend, backend, decoder = qwen_files(directory, options, aligner=True)
    aligner = QwenForceAligner(
        AlignerConfig(
            model_dir=directory.as_posix(),
            encoder_frontend_fn=frontend.as_posix(),
            encoder_backend_fn=backend.as_posix(),
            llm_fn=decoder.as_posix(),
            onnx_provider=provider,
            llm_use_gpu=use_gpu,
            n_ctx=options.get("alignerNCtx", 3072),
            dml_pad_to=options.get("alignerDmlPadTo", 30),
        )
    )
    encoder = aligner.engine.encoder
    return aligner, gguf_backend((encoder.sess_fe, encoder.sess_be), use_gpu)


def subtitle_ranges(text, timings):
    start = 0
    punctuation = r"[，,、；;：:。！？!?]+|\.(?=$|[^A-Za-z0-9_])"
    for boundary in re.finditer(punctuation, text):
        end = boundary.end()
        hard_break = any(char in "。！？.!?" for char in boundary.group())
        if not hard_break:
            starts = [span[0] for i, span in timings.items() if start <= i < end]
            if not starts or starts[-1] - starts[0] < 4.0:
                continue
        yield start, end
        start = end
    yield start, len(text)


def sentence_segments(text, intervals, duration, offset):
    # Transfer timings from recognized words to the text while retaining punctuation.
    source_chars = []
    source_tokens = []
    for token_index, (word, _, _) in enumerate(intervals):
        for character in word.lower():
            if character.isalnum():
                source_chars.append(character)
                source_tokens.append(token_index)
    text_indexes = [index for index, ch in enumerate(text) if ch.isalnum()]
    target_chars = [text[index].lower() for index in text_indexes]
    matcher = SequenceMatcher(None, source_chars, target_chars, autojunk=False)
    matched_tokens = {}
    for match in matcher.get_matching_blocks():
        for delta in range(match.size):
            matched_tokens[text_indexes[match.b + delta]] = source_tokens[
                match.a + delta
            ]
    if not matched_tokens:
        raise RuntimeError("Speech model returned no usable timestamps")

    timings = {index: intervals[token][1:] for index, token in matched_tokens.items()}
    segments = []
    token_segments = {}
    pending = ""
    for first, last in subtitle_ranges(text, timings):
        sentence = text[first:last].strip()
        if not sentence:
            continue
        spans = [timings[index] for index in range(first, last) if index in timings]
        if not spans:
            if segments:
                segments[-1]["text"] += sentence
            else:
                pending += sentence
            continue
        start = max(0.0, min(spans[0][0], duration))
        end = max(start, min(spans[-1][1], duration))
        if end == start:
            if segments:
                segments[-1]["text"] += sentence
            else:
                pending += sentence
            continue
        for index in range(first, last):
            if index in matched_tokens:
                token_segments.setdefault(matched_tokens[index], len(segments))
        segments.append(
            {
                "start": offset + start,
                "end": offset + end,
                "text": pending + sentence,
                "tokens": [],
            }
        )
        pending = ""
    if not segments:
        raise RuntimeError("Speech model returned no usable subtitle intervals")

    segment_starts = [segment["start"] for segment in segments]
    for token_index, (word, start, end) in enumerate(intervals):
        start = offset + max(0.0, min(start, duration))
        end = max(start, offset + min(end, duration))
        segment_index = token_segments.get(token_index)
        if segment_index is None:
            segment_index = max(0, bisect_right(segment_starts, start) - 1)
        segments[segment_index]["tokens"].append(
            {"start": start, "end": end, "text": word}
        )
    return segments


def native_intervals(result, duration):
    return [
        (word, start, end)
        for word, start, end in zip(
            result.tokens, result.timestamps, [*result.timestamps[1:], duration]
        )
        if word.strip() and math.isfinite(start) and math.isfinite(end)
    ]


def paraformer_text(text, hotwords):
    # The raw transcript keeps ordinary word boundaries, but may separate spelled letters.
    initialisms = {word.lower(): word for word in PARAFORMER_INITIALISMS}
    initialisms.update(
        (word.lower(), word)
        for word in hotwords
        if len(word) >= 2 and word.isascii() and word.isalpha() and word.isupper()
    )
    pattern = re.compile(
        "|".join(sorted(initialisms, key=lambda word: (-len(word), word)))
    )

    def join_letters(match):
        letters = "".join(match.group().split())
        parts = []
        end = 0
        for known in pattern.finditer(letters.lower()):
            if known.start() > end:
                parts.append(letters[end : known.start()])
            parts.append(initialisms[known.group()])
            end = known.end()
        if end < len(letters):
            parts.append(letters[end:])
        return " ".join(parts)

    return SPELLED_LETTERS.sub(join_letters, re.sub(r"@@\s*", "", text))


class Worker:
    def __init__(self):
        self.engine_key = None
        self.engine = None
        self.engine_primed = False
        self.backend = None
        self.aligner_key = None
        self.aligner_process = None
        self.aligner_deadline = None
        self.punctuation_key = None
        self.punctuation = None
        self.hotwords = None

    def load_engine(self, name, directory, provider, use_gpu, options):
        engine_options = {
            key: value
            for key, value in options.items()
            if not key.startswith("aligner")
            and key not in {"temperature", "itn", "punctuationRevision"}
        }
        key = (
            name,
            directory,
            provider,
            use_gpu,
            json.dumps(engine_options, sort_keys=True),
        )
        if self.engine_key != key:
            if self.engine is not None:
                self.engine.cleanup()
                self.engine = None
                self.engine_key = None
            self.engine, self.backend = load_model(
                lambda actual_onnx, actual_gpu: create_engine(
                    name, directory, actual_onnx, actual_gpu, engine_options
                ),
                provider,
                use_gpu,
            )
            self.engine_key = key
            self.engine_primed = False
            self.hotwords = None

    def align(self, root, provider, use_gpu, options, audio, text, language):
        aligner_options = {
            key: value
            for key, value in options.items()
            if key.startswith("aligner")
            and key not in {"alignerAvailable", "alignerIdleSeconds"}
        }
        directory = root / options.get(
            "alignerModelDirectory", MODEL_DIRECTORIES["aligner"]
        )
        provider = provider_name(options.get("alignerOnnxProvider", provider))
        use_gpu = options.get("alignerUseGpu", use_gpu)
        key = (
            directory,
            provider,
            use_gpu,
            json.dumps(aligner_options, sort_keys=True),
        )
        if (
            self.aligner_key != key
            or self.aligner_process is None
            or self.aligner_process.poll() is not None
        ):
            self.release_aligner()
            # Releasing DirectML sessions in this process can invalidate the recognizer.
            self.aligner_process = subprocess.Popen(
                [sys.executable, __file__, "--aligner"],
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                encoding="utf-8",
                creationflags=subprocess.CREATE_NO_WINDOW,
            )
            self.aligner_key = key
        process = self.aligner_process
        payload = {
            "directory": directory.as_posix(),
            "provider": provider,
            "useGpu": use_gpu,
            "options": aligner_options,
            "audio": base64.b64encode(audio).decode("ascii"),
            "text": text,
            "language": language,
        }
        try:
            process.stdin.write(json.dumps(payload, ensure_ascii=False) + "\n")
            process.stdin.flush()
            line = process.stdout.readline()
            if not line:
                raise RuntimeError("The speech aligner stopped without a response")
            response = json.loads(line)
            if "error" in response:
                raise RuntimeError(response["error"])
            return response["intervals"], response["backend"]
        finally:
            idle_seconds = options.get("alignerIdleSeconds", ALIGNER_IDLE_SECONDS)
            self.aligner_deadline = monotonic() + idle_seconds if idle_seconds else None

    def release_aligner(self):
        process = self.aligner_process
        self.aligner_process = None
        self.aligner_key = None
        self.aligner_deadline = None
        if process is not None:
            with suppress(OSError, subprocess.TimeoutExpired):
                if process.poll() is None:
                    process.kill()
                    process.wait(timeout=3)
            with suppress(OSError):
                process.stdin.close()
            process.stdout.close()

    def release_idle_aligner(self):
        if self.aligner_deadline is not None and monotonic() >= self.aligner_deadline:
            self.release_aligner()

    def load_punctuation(self, root, options):
        from core.server.engines.ct_transformer.punc_engine import (
            CTTransformerPuncEngine,
        )

        model = model_file(root / MODEL_DIRECTORIES["punctuation"], "model.onnx")
        key = (model, options.get("punctuationRevision"))
        if self.punctuation_key != key:
            self.punctuation = CTTransformerPuncEngine(model.as_posix())
            self.punctuation_key = key

    def handle(self, request):
        import numpy as np

        from core.server.engines.base import EngineCapabilities

        name = request["engine"]
        if name not in {"qwen_asr", "fun_asr_nano", "sensevoice", "paraformer"}:
            raise ValueError(f"Unsupported speech engine: {name}")
        task = request["task"]
        if task not in {"file", "dictation"}:
            raise ValueError(f"Unsupported speech task: {task}")
        operation = request.get("operation", "recognize")
        if operation not in {"prepare", "recognize"}:
            raise ValueError(f"Unsupported speech operation: {operation}")
        options = request.get("options") or {}
        root = Path(request["modelRoot"]).resolve()
        directory = root / options.get("modelDirectory", MODEL_DIRECTORIES[name])
        provider = provider_name(request["onnxProvider"])
        use_gpu = request["useGpu"]
        if options.get("vulkanForceFp32", False):
            os.environ["GGML_VK_DISABLE_F16"] = "1"
        if name in {"qwen_asr", "fun_asr_nano"}:
            # Check files before invoking the native library.
            if not directory.is_dir():
                raise FileNotFoundError(f"Missing speech model directory: {directory}")
            use_gpu = vulkan_available(use_gpu)

        if operation == "recognize":
            audio = np.frombuffer(
                base64.b64decode(request["audio"], validate=True), dtype="<f4"
            )
            if not np.isfinite(audio).all():
                raise ValueError("Audio contains non-finite samples")
        self.load_engine(name, directory, provider, use_gpu, options)
        backend = f"{name} ({self.backend})"
        if operation == "prepare":
            if name == "qwen_asr" and not self.engine_primed:
                # The encoder has warmed up at construction. Run the decoder once as well.
                stream = self.engine.create_stream()
                stream.accept_waveform(
                    SAMPLE_RATE, np.zeros(SAMPLE_RATE, dtype=np.float32)
                )
                self.engine.decode_stream(stream, temperature=0.0)
                self.engine_primed = True
            if name == "paraformer":
                self.load_punctuation(root, options)
            return {"backend": backend}
        hotwords = tuple(
            dict.fromkeys(word.strip() for word in request["hotwords"] if word.strip())
        )
        if (
            EngineCapabilities.HOTWORDS in self.engine.capabilities
            and hotwords != self.hotwords
        ):
            self.engine.update_hotwords(list(hotwords))
            self.hotwords = hotwords
        language = (request.get("language") or "auto").lower()
        language = LANGUAGE_ALIASES.get(language.split("-")[0], language)
        segments = []
        aligner_backend = None
        chunk_seconds = options.get("chunkSize", 80) if name == "qwen_asr" else 30
        if task == "file":
            # Keep timestamp input within the aligner's context window.
            chunk_seconds = min(chunk_seconds, 30)
        if not math.isfinite(chunk_seconds) or chunk_seconds < 1 or chunk_seconds > 120:
            raise ValueError("chunkSize must be between 1 and 120 seconds")
        chunk_samples = int(chunk_seconds * SAMPLE_RATE)
        for position in range(0, len(audio), chunk_samples):
            chunk = audio[position : position + chunk_samples]
            duration = len(chunk) / SAMPLE_RATE
            if duration < 0.1:
                continue
            offset = position / SAMPLE_RATE
            stream = self.engine.create_stream()
            stream.accept_waveform(SAMPLE_RATE, chunk)
            context = ", ".join(hotwords) if name == "qwen_asr" and hotwords else None
            self.engine.decode_stream(
                stream,
                context=context,
                language=language,
                temperature=options.get("temperature", 0.4),
                itn=options.get("itn", True),
            )
            self.engine_primed = True
            result = stream.result
            text = (
                paraformer_text(result.text, hotwords)
                if name == "paraformer"
                else result.text.replace("@@", "")
            )
            text = " ".join(text.split())
            if not text:
                continue
            if name == "paraformer":
                self.load_punctuation(root, options)
                text = self.punctuation.engine.add_punctuation(text)
                text = re.sub(
                    r"(?<=[\u3400-\u9fff])(?=[A-Za-z])|(?<=[A-Za-z])(?=[\u3400-\u9fff])",
                    " ",
                    text,
                )
            if task == "dictation":
                segments.append(
                    {"start": offset, "end": offset + duration, "text": text}
                )
                continue
            # Keep individual letter timing if punctuation divides a spelled sequence.
            timed_result = (
                stream.internal_stream.result if name == "paraformer" else result
            )
            intervals = native_intervals(timed_result, duration)
            if (
                not intervals
                and name in {"qwen_asr", "fun_asr_nano"}
                and options.get("alignerAvailable", True)
            ):
                intervals, aligner_backend = self.align(
                    root, provider, use_gpu, options, chunk, text, language
                )
            segments.extend(sentence_segments(text, intervals, duration, offset))
        return {
            "segments": segments,
            "backend": backend,
            "alignerBackend": aligner_backend,
        }


class AlignerWorker:
    def __init__(self):
        self.engine = None
        self.backend = None

    def handle(self, request):
        import numpy as np

        if self.engine is None:
            directory = Path(request["directory"])
            self.engine, self.backend = load_model(
                lambda actual_onnx, actual_gpu: create_aligner(
                    directory, actual_onnx, actual_gpu, request["options"]
                ),
                request["provider"],
                vulkan_available(request["useGpu"]),
            )
        audio = np.frombuffer(
            base64.b64decode(request["audio"], validate=True), dtype="<f4"
        )
        result = self.engine.align(
            audio=audio, text=request["text"], language=request["language"]
        )
        return {
            "backend": self.backend,
            "intervals": [
                (item.text, float(item.start_time), float(item.end_time))
                for item in result.items
            ],
        }


def wait_for_pipe_until(deadline):
    handle = msvcrt.get_osfhandle(sys.stdin.fileno())
    peek = ctypes.windll.kernel32.PeekNamedPipe
    peek.argtypes = [
        wintypes.HANDLE,
        wintypes.LPVOID,
        wintypes.DWORD,
        wintypes.LPDWORD,
        wintypes.LPDWORD,
        wintypes.LPDWORD,
    ]
    peek.restype = wintypes.BOOL
    available = wintypes.DWORD()
    while (remaining := deadline - monotonic()) > 0:
        if (
            not peek(handle, None, 0, None, ctypes.byref(available), None)
            or available.value
        ):
            return
        sleep(min(remaining, PIPE_POLL_SECONDS))


def respond(protocol, worker, line):
    try:
        response = worker.handle(json.loads(line))
        message = json.dumps(response, ensure_ascii=False, allow_nan=False)
    except Exception as error:
        message = json.dumps({"error": str(error)}, ensure_ascii=False)
    protocol.write(message + "\n")
    protocol.flush()


def main():
    sys.dont_write_bytecode = True
    sys.stdin.reconfigure(encoding="utf-8-sig")
    sys.stderr.reconfigure(encoding="utf-8", errors="backslashreplace")
    protocol = os.fdopen(os.dup(sys.stdout.fileno()), "w", encoding="utf-8")
    os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
    with protocol:
        if sys.argv[1:] == ["--aligner"]:
            aligner = AlignerWorker()
            for line in sys.stdin:
                respond(protocol, aligner, line)
            return
        worker = Worker()
        try:
            while True:
                if worker.aligner_deadline is not None:
                    wait_for_pipe_until(worker.aligner_deadline)
                    worker.release_idle_aligner()
                line = sys.stdin.readline()
                if not line:
                    return
                respond(protocol, worker, line)
        finally:
            worker.release_aligner()


if __name__ == "__main__":
    main()
