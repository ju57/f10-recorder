#!/usr/bin/env bash
# Run in a fresh directory containing a patched ffmpeg-9.0.2/ source tree.
set -euo pipefail
test "$(cat ffmpeg-9.0.2/RELEASE)" = 9.0.2
mkdir build
cd build
../ffmpeg-9.0.2/configure \
 --disable-autodetect \
 --disable-doc \
 --disable-ffplay \
 --disable-ffprobe \
 --disable-everything \
 --disable-w32threads \
 --enable-pthreads \
 --enable-static \
 --disable-shared \
 --disable-debug \
 --enable-zlib \
 --enable-d3d11va \
 --enable-ffnvcodec \
 --enable-nvenc \
 --enable-indev=lavfi \
 --enable-demuxer=rawvideo,matroska,mpegts,mov,concat,image2,h264,hevc,av1 \
 --enable-muxer=pcm_f32le,rawvideo,null,matroska,mpegts,segment,mp4,mov,adts,image2 \
 --enable-protocol=file,pipe \
 --enable-filter=astats,ashowinfo,asettb,gfxcapture,ddagrab,settb,setpts,asetpts,fps,showinfo,testsrc2,aresample,scale,format,hwdownload,hwupload,color,sine,crop,split,asplit,select,aselect,trim,atrim,nullsink,anullsink,anull,null,volume,aformat \
 --enable-decoder=rawvideo,wrapped_avframe,h264,hevc,av1,aac,pcm_f32le,pcm_s16le,png \
 --enable-encoder=rawvideo,wrapped_avframe,h264_nvenc,hevc_nvenc,av1_nvenc,aac,pcm_f32le,pcm_s16le,png \
 --enable-bsf=setts,h264_mp4toannexb,hevc_mp4toannexb,aac_adtstoasc,extract_extradata \
 --enable-parser=h264,hevc,av1,aac \
 --extra-ldflags="-static -Wl,--no-insert-timestamp,-s"
# Avoid embedding absolute source paths in assertion messages. These are
# compile flags only, so they do not enter the reported configure options.
printf '\nCFLAGS += -ffile-prefix-map=%s=ffmpeg-9.0.2\nCXXFLAGS += -ffile-prefix-map=%s=ffmpeg-9.0.2\n' \
    "$(cygpath -am ../ffmpeg-9.0.2)" "$(cygpath -am ../ffmpeg-9.0.2)" >> ffbuild/config.mak
# ld already stripped the program. A second GNU strip would stamp the PE.
make -r -j"${JOBS:-4}" ffmpeg_g.exe
cp ffmpeg_g.exe ffmpeg.exe
sha256sum ffmpeg.exe
