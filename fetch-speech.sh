#!/bin/zsh
# Gets Telegram's TinyASR into Speech/, which git ignores: the English model, and its library built for
# each architecture named, such as ./fetch-speech.sh arm64 x86_64. Skips whatever is already there.
set -eu
cd "${0:A:h}"

library_commit=8fe38ebb62eb4a3e20956a19eebe41331d333bcf
model_commit=cff162d1ec1a8cd3bd18ad1ac893c5718f9a4f98
typeset -A models=(
    en.tzf.gz 90099a89382206519d84202a902d818cac6779187932e2b1f4571c48ba314574
    silero_vad.onnx.gz 4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13
)

mkdir -p Speech
for name checksum in ${(kv)models}; do
    if [[ -f Speech/$name ]] && print "$checksum  Speech/$name" | shasum -a 256 --check --status; then continue; fi
    print "Downloading $name"
    curl -fL --retry 3 --progress-bar -o "Speech/$name.part" \
        "https://huggingface.co/TelegramMessenger/TinyASR/resolve/$model_commit/models/$name"
    print "$checksum  Speech/$name.part" | shasum -a 256 --check --status || {
        print -u2 "$name doesn't match its checksum"; exit 1
    }
    mv "Speech/$name.part" "Speech/$name"
done

source_dir=Speech/tinyasr-$library_commit
if [[ ! -f $source_dir/.complete ]]; then
    print "Downloading the TinyASR library"
    rm -rf "$source_dir"
    git init -q "$source_dir"
    # The repository holds every language's models, over 1 GB. Take only the library's source.
    git -C "$source_dir" remote add origin https://github.com/dkaraush/tinyasr.git
    git -C "$source_dir" config remote.origin.promisor true
    git -C "$source_dir" config remote.origin.partialclonefilter blob:none
    git -C "$source_dir" sparse-checkout set --no-cone /src/ /include/ /Cargo.toml /LICENSE
    git -C "$source_dir" fetch -q --depth 1 --filter=blob:none origin "$library_commit"
    git -C "$source_dir" checkout -q FETCH_HEAD
    touch "$source_dir/.complete"
fi
ln -sfn "${source_dir:t}" Speech/tinyasr

for arch in "$@"; do
    [[ -f $source_dir/libtinyasr-$arch.a ]] && continue
    if ! command -v cargo >/dev/null; then
        print -u2 "Building Parra needs Rust: https://rustup.rs"
        exit 1
    fi
    target="${arch/arm64/aarch64}-apple-darwin"
    if command -v rustup >/dev/null; then rustup target add "$target"; fi
    MACOSX_DEPLOYMENT_TARGET=11.0 cargo build --release --features c-api --target "$target" \
        --manifest-path "$source_dir/Cargo.toml"
    cp "$source_dir/target/$target/release/libtinyasr.a" "$source_dir/libtinyasr-$arch.a"
done
