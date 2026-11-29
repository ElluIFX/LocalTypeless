import json
import sys
from difflib import SequenceMatcher

import srt


def normalized(text):
    return "".join(character for character in text.casefold() if character.isalnum())


def align_indexes(source, target, source_indices):
    if source == target:
        return source_indices

    prefix = 0
    for left, right in zip(source, target):
        if left != right:
            break
        prefix += 1
    suffix = 0
    for left, right in zip(reversed(source[prefix:]), reversed(target[prefix:])):
        if left != right:
            break
        suffix += 1

    source_end = len(source) - suffix
    target_end = len(target) - suffix
    source_middle = source[prefix:source_end]
    target_middle = target[prefix:target_end]
    target_indices = [-1] * len(target)
    target_indices[:prefix] = source_indices[:prefix]
    target_indices[target_end:] = source_indices[source_end:]
    matching = SequenceMatcher(
        None,
        source_middle,
        target_middle,
        autojunk=max(len(source_middle), len(target_middle)) > 4096,
    )
    for block in matching.get_matching_blocks():
        start = prefix + block.b
        source_start = prefix + block.a
        target_indices[start : start + block.size] = source_indices[
            source_start : source_start + block.size
        ]
    return target_indices


def realign(lines, tokens):
    source_parts = [normalized(token["text"]) for token in tokens]
    source = "".join(source_parts)
    source_indices = [index for index, part in enumerate(source_parts) for _ in part]
    lines = [line.strip() for line in lines if line.strip()]
    target_parts = [normalized(line) for line in lines]
    target = "".join(target_parts)
    if not target or not source:
        return {"error": "unaligned"}

    target_indices = align_indexes(source, target, source_indices)

    cues = []
    offset = 0
    previous_end = 0
    for text, part in zip(lines, target_parts):
        length = len(part)
        matched = [
            index for index in target_indices[offset : offset + length] if index >= 0
        ]
        offset += length
        if not matched:
            return {"error": "unaligned"}
        start = max(previous_end, tokens[matched[0]]["start"])
        end = tokens[matched[-1]]["end"]
        if end <= start:
            return {"error": "unaligned"}
        cues.append({"start": start, "end": end, "text": text})
        previous_end = end
    return {"cues": cues}


def main():
    try:
        request = json.load(sys.stdin)
        if request["action"] == "realign":
            response = realign(request["lines"], request["tokens"])
        elif request["action"] == "readSrt":
            response = {
                "cues": [
                    {
                        "start": cue.start.total_seconds(),
                        "end": cue.end.total_seconds(),
                        "text": cue.content,
                    }
                    for cue in srt.parse(request["text"])
                ]
            }
        else:
            response = {"error": "invalid"}
    except (ValueError, TypeError, KeyError, srt.SRTParseError):
        response = {"error": "invalid"}
    json.dump(response, sys.stdout, ensure_ascii=False)


if __name__ == "__main__":
    main()
