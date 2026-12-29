# Built-in `ffmpeg-lite` (Stripped Decoder-Only Build)

Place your stripped Windows `ffmpeg.exe` (and optional `ffprobe.exe`) in this folder.
DejaVid can read metadata using `ffmpeg -i` alone if `ffprobe.exe` is omitted to save space.

## Recommended Minimal LGPL Configure Flags (No Encoders / No Network Bloat)
```bash
./configure \
  --disable-everything \
  --disable-network \
  --disable-doc \
  --enable-protocol=file,pipe \
  --enable-demuxer=mov,matroska,avi,flv,asf,mpegts \
  --enable-decoder=h264,hevc,vp8,vp9,av1,mpeg4,mpeg2video,msmpeg4v3,wmv3,mjpeg \
  --enable-filter=scale,crop,format,pad,hstack \
  --enable-muxer=rawvideo,image2 \
  --enable-encoder=rawvideo,mjpeg \
  --enable-hwaccel=h264_d3d11va,hevc_d3d11va,vp9_d3d11va,av1_d3d11va
```
