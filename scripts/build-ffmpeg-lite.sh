#!/usr/bin/env bash
# Reproducible helper to cross-compile a tiny, statically linked, LGPL, decoder-only
# Windows x64 ffmpeg.exe (~8-15 MB) for src/DejaVid.App/Tools/ffmpeg-lite/.
set -euo pipefail

FFMPEG_VERSION="${1:-7.1}"
RAW_OUT_DIR="${2:-$(pwd)/out-ffmpeg-lite}"
mkdir -p "$RAW_OUT_DIR"
OUT_DIR="$(cd "$RAW_OUT_DIR" && pwd)"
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
  --extra-ldflags="-static -static-libgcc" \
  --enable-small \
  --disable-debug \
  --disable-doc \
  --disable-ffplay \
  --disable-ffprobe \
  --disable-network \
  --disable-autodetect \
  --disable-everything \
  --enable-d3d11va \
  --enable-protocol=file,pipe \
  --enable-demuxer=mov,matroska,avi,flv,asf,mpegts,mpegps,image2 \
  --enable-parser=h264,hevc,vp8,vp9,av1,mpeg4video,mpegvideo,mjpeg \
  --enable-bsf=h264_mp4toannexb,hevc_mp4toannexb \
  --enable-decoder=h264,hevc,vp8,vp9,av1,mpeg4,mpeg2video,msmpeg4v3,wmv3,vc1,mjpeg,flv,h263 \
  --enable-filter=scale,crop,format,pad,hstack \
  --enable-muxer=rawvideo,image2 \
  --enable-encoder=rawvideo,mjpeg \
  --enable-hwaccel=h264_d3d11va,hevc_d3d11va,vp9_d3d11va,av1_d3d11va,mpeg2_d3d11va,vc1_d3d11va,wmv3_d3d11va

make -j"$(nproc)"
x86_64-w64-mingw32-strip --strip-all ffmpeg.exe
cp ffmpeg.exe "$OUT_DIR/ffmpeg.exe"
ls -lh "$OUT_DIR/ffmpeg.exe"
echo "Done! Stripped Windows ffmpeg-lite ready at $OUT_DIR/ffmpeg.exe"
