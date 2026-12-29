#!/usr/bin/env bash
# Reproducible helper to build a stripped, LGPL, decoder-only Windows x64 ffmpeg.exe (~10-25 MB)
# for src/DejaVid.App/Tools/ffmpeg-lite/ using MinGW-w64 cross-compilation (Linux or MSYS2).
set -euo pipefail

FFMPEG_VERSION="${1:-7.1}"
OUT_DIR="${2:-$(pwd)/out-ffmpeg-lite}"

mkdir -p "$OUT_DIR"
WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

echo "Downloading FFmpeg ${FFMPEG_VERSION}..."
curl -fsSL "https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz" -o "$WORK_DIR/ffmpeg.tar.xz"
tar -xf "$WORK_DIR/ffmpeg.tar.xz" -C "$WORK_DIR"
cd "$WORK_DIR/ffmpeg-${FFMPEG_VERSION}"

./configure \
  --arch=x86_64 \
  --target-os=mingw32 \
  --cross-prefix=x86_64-w64-mingw32- \
  --pkg-config=pkg-config \
  --extra-ldflags="-static" \
  --disable-debug \
  --disable-doc \
  --disable-ffplay \
  --disable-network \
  --disable-everything \
  --enable-protocol=file,pipe \
  --enable-demuxer=mov,matroska,avi,flv,asf,mpegts \
  --enable-decoder=h264,hevc,vp8,vp9,av1,mpeg4,mpeg2video,msmpeg4v3,wmv3,mjpeg \
  --enable-filter=scale,crop,format,pad,hstack \
  --enable-muxer=rawvideo,image2 \
  --enable-encoder=rawvideo,mjpeg \
  --enable-hwaccel=h264_d3d11va,hevc_d3d11va,vp9_d3d11va,av1_d3d11va

make -j"$(nproc)"
x86_64-w64-mingw32-strip ffmpeg.exe
cp ffmpeg.exe "$OUT_DIR/ffmpeg.exe"
ls -lh "$OUT_DIR/ffmpeg.exe"
echo "Done! Copy $OUT_DIR/ffmpeg.exe into src/DejaVid.App/Tools/ffmpeg-lite/"
