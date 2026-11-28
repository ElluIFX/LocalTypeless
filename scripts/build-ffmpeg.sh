#!/usr/bin/env bash
set -euo pipefail

# Use a MinGW-w64 x86_64 cross toolchain, NASM and GNU Make.
output=$(realpath -m "${1:?Supply the output directory for the Windows media tools}")
source_archive=${2:+$(realpath "$2")}
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cd "$work"
if [[ -z "$source_archive" ]]; then
    source_archive=$work/ffmpeg.tar.gz
    curl -fL --retry 2 -o "$source_archive" https://codeload.github.com/FFmpeg/FFmpeg/tar.gz/refs/tags/n9.1
fi
echo "0ac7c9b9806b58eda00a528dcba316a2f33d291d949438900efa811d04b051bd  $source_archive" | sha256sum -c
tar -xf "$source_archive" --strip-components=1
./configure --arch=x86_64 --target-os=mingw32 --cross-prefix=x86_64-w64-mingw32- \
    --prefix=/usr/local --enable-shared --disable-static --disable-autodetect \
    --disable-pthreads --enable-w32threads --extra-ldflags=-static-libgcc \
    --enable-gpl --enable-version3 --disable-debug --disable-doc --disable-ffplay \
    --disable-avdevice --disable-network --disable-hwaccels --disable-protocols --enable-protocol=file,pipe \
    --disable-encoders --enable-encoder=pcm_f32le --disable-muxers --enable-muxer=pcm_f32le \
    --disable-filters --enable-filter=aresample,aformat,anull,atrim
make -j"${JOBS:-$(nproc)}"
make DESTDIR="$work/install" install
mkdir -p "$output"
cp "$work/install/usr/local/bin/"{ffmpeg.exe,ffprobe.exe,*.dll} "$output/"
imports=$(x86_64-w64-mingw32-objdump -p "$work/install/usr/local/bin/"*.dll)
if [[ "$imports" == *"DLL Name: libwinpthread-1.dll"* ]]; then
    cp "$(x86_64-w64-mingw32-gcc -print-file-name=libwinpthread-1.dll)" "$output/"
fi
