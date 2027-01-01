#!/usr/bin/env bash
set -euo pipefail

platform=${1:-x64}
case $platform in
    x64) arch=x86_64 ;;
    ARM64) arch=aarch64 ;;
    *) echo "Usage: $0 [x64|ARM64]" >&2; exit 2 ;;
esac

script_dir=$(cd "$(dirname "$0")" && pwd)
mkdir -p /tmp/nagi-mpv-slim
root=$(mktemp -d /tmp/nagi-mpv-slim/build.XXXXXXXX)
cd "$root"
echo "Building in $root"
export PATH="$root/llvm/bin:$root/env/bin:/usr/local/bin:/usr/bin:/bin"
export TMPDIR=$root XDG_CACHE_HOME=$root/cache
python3 -m venv --without-pip env
wheel=pip-26.3.1-py3-none-any.whl
curl -fsSL "https://files.pythonhosted.org/packages/81/58/267b69da183283de67d6f1567dca30b7725f556a5a96451a096e426097e4/$wheel" -o "$wheel"
echo "5a08f47025d7d2502ca1434017098ba9ad26ab253cbfde8065aa4accc0d22afb  $wheel" | sha256sum -c -
PYTHONPATH="$root/$wheel" env/bin/python -m pip install meson==1.13.1 ninja==1.13.2 Jinja2==3.1.6 Mako==1.4.3 MarkupSafe==3.0.4

fetch() {
    local name=$1 url=$2 hash=$3
    mkdir -p "$name"
    curl -fLsS "$url" -o "$name.tar"
    echo "$hash  $name.tar" | sha256sum -c -
    tar xf "$name.tar" --strip-components=1 -C "$name"
}

fetch llvm https://github.com/mstorsjo/llvm-mingw/releases/download/20261215/llvm-mingw-20261215-ucrt-ubuntu-22.04-x86_64.tar.xz \
    7f4e94c4c3a22644d55d161c15c3c0cb4aae2373a83af87e460bb8c0af7058be
fetch ffmpeg https://github.com/FFmpeg/FFmpeg/archive/baa68e68b34e2de912eb7e94342cebd2545f05ed.tar.gz \
    a533cd8e097f2c65e8ebf523ab567817a79ecc9399c5bc5405be0aaf5b79a1f1
fetch mpv https://github.com/mpv-player/mpv/archive/refs/tags/v0.42.0.tar.gz \
    bcfebbfa2b65a6d88dc97ea18117831072373e38b5785a2afb874ed4df5070dd
fetch ass https://github.com/libass/libass/archive/refs/tags/0.17.4.tar.gz \
    c287d180d93dc9c9021872574b618ac49027e84cc90e1289318b1ee68bb42251
fetch ft https://github.com/freetype/freetype/archive/refs/tags/VER-2-13-3.tar.gz \
    bc5c898e4756d373e0d991bab053036c5eb2aa7c0d5c67e8662ddc6da40c4103
fetch hb https://github.com/harfbuzz/harfbuzz/archive/refs/tags/11.2.1.tar.gz \
    057d5754c3ac0c499bbf4d729d52acf134c7bb4ba8868ba22e84ae96bc272816
fetch bidi https://github.com/fribidi/fribidi/archive/refs/tags/v1.0.16.tar.gz \
    5a1d187a33daa58fcee2ad77f0eb9d136dd6fa4096239199ba31e850d397e8a8
fetch placebo https://github.com/haasn/libplacebo/archive/refs/tags/v7.387.0.tar.gz \
    f9e62d3774a9c4cfd198ec3abaa88294aaade2e31c04d5ab02bcf4abc98b1df5
fetch placebo/3rdparty/fast_float https://github.com/fastfloat/fast_float/archive/97b54ca9e75f5303507699d27c6b4f4efe4641a1.tar.gz \
    2b132274539286e41f37857cac22aa8441d21bd86d55de825a3342b149f66801
fetch placebo/3rdparty/Vulkan-Headers https://github.com/KhronosGroup/Vulkan-Headers/archive/74d8a6cb930c68ef617b202c3ff3c59d919e086b.tar.gz \
    75967a8288ff16044a86d1af462b96d2e75c435937efb75f2bb4102ab0382f29

patch -d placebo -p1 < "$script_dir/libplacebo.patch"

target=$arch-w64-mingw32
mkdir -p "$arch"
cd "$arch"
prefix=$PWD/install
export PKG_CONFIG_LIBDIR=$prefix/lib/pkgconfig
flags="-ffunction-sections -fdata-sections -flto=thin"

mkdir -p ff
(
    cd ff
    ../../ffmpeg/configure --prefix="$prefix" --target-os=mingw32 --arch="$arch" \
        --enable-cross-compile --cross-prefix="$target-" --cc="$target-clang" --cxx="$target-clang++" \
        --disable-autodetect --disable-debug --disable-doc \
        --disable-programs --disable-avdevice --disable-everything \
        --extra-cflags="$flags" --enable-schannel \
        --enable-protocol=file,http,https,tcp,tls,pipe,data,crypto \
        --enable-demuxer=aa,mpegps,mp3,flac,wav,ogg,mov,aac,asf,aiff,ape,wv,tta,matroska,ac3,eac3,dts,caf,dsf,iff,mpc,mpc8,tak,amr,au,hls,mpegts \
        --enable-decoder='pcm_*,dsd_*,mp3,mp3float,mp2,mp1,flac,alac,aac,aac_latm,opus,vorbis,wmav1,wmav2,wmalossless,wmapro,ape,wavpack,tta,ac3,eac3,dca,mpc7,mpc8,tak,amrnb,amrwb,adpcm_ima_wav,adpcm_ms' \
        --enable-parser=aac,aac_latm,mpegaudio,flac,opus,vorbis,ac3,dca,tak \
        --enable-filter=anull,aresample,aformat,volume,equalizer,ebur128,astats,pan,atempo,atrim,asetpts
    make -j10 install
)

cat >cross.ini <<EOF
[binaries]
c = '$target-clang'
cpp = '$target-clang++'
ar = '$target-ar'
strip = '$target-strip'
windres = '$target-windres'
pkg-config = 'pkg-config'
[host_machine]
system = 'windows'
cpu_family = '$arch'
cpu = '$arch'
endian = 'little'
[built-in options]
c_args = ['-Oz','-ffunction-sections','-fdata-sections','-flto=thin']
cpp_args = ['-Oz','-ffunction-sections','-fdata-sections','-flto=thin']
c_link_args = ['-static','-Wl,--gc-sections,--icf=all','-flto=thin','-lc++']
cpp_link_args = ['-static','-Wl,--gc-sections,--icf=all','-flto=thin']
EOF

build() {
    local name=$1
    shift
    meson setup "$name" "../$name" --cross-file=cross.ini --prefix="$prefix" \
        --libdir=lib --default-library=static --buildtype=minsize -Db_ndebug=true \
        -Dauto_features=disabled --wrap-mode=nofallback "$@"
    ninja -C "$name" -j6 install
}

build bidi -Ddocs=false -Dbin=false -Dtests=false
build ft
build hb -Dtests=disabled -Dutilities=disabled -Dfreetype=enabled
build ass -Drequire-system-font-provider=false
build placebo -Ddemos=false -Dcpp_eh=none -Dcpp_rtti=false

meson setup mpv ../mpv --cross-file=cross.ini --prefix=/usr --prefer-static \
    --buildtype=minsize --strip --wrap-mode=nofallback -Db_ndebug=true -Dauto_features=disabled \
    -Dgpl=false -Dgl=disabled -Dlua=disabled -Dlibmpv=true -Dcplayer=false -Dwin32-threads=enabled -Dwasapi=enabled -Dbuild-date=false
DESTDIR="$prefix" ninja -C mpv -j8 install
dll=$prefix/usr/bin/libmpv-2.dll
llvm-objdump -p "$dll" | grep 'DLL Name'
output=$script_dir/bin/$platform
mkdir -p "$output"
cp "$dll" "$root/mpv/LICENSE.LGPL" "$output/"
stat -c '%n (%s bytes)' "$output/libmpv-2.dll"
