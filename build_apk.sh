#!/usr/bin/env bash
# ============================================================================
#  The Caretaker -> Android APK
#  Запускати на Linux / WSL2 (Ubuntu) / GitHub Actions. NativeAOT для Android не збирається з Windows напряму.
#  Використання:   ./build_apk.sh [release|debug]
#  Потрібно: .NET SDK 8, JDK 17, Android SDK (platform 34, build-tools, NDK r26+), Gradle 8.7+ (або gradlew), curl, python3
# ============================================================================
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BUILD_TYPE="${1:-release}"
RAYLIB_TAG="${RAYLIB_TAG:-6.0}"      # ПОВИНЕН відповідати версії raylib, під яку зібрано Raylib-cs 8.x (див. README)

say() { printf '\n\033[1;36m== %s\033[0m\n' "$*"; }
die() { printf '\n\033[1;31mПОМИЛКА: %s\033[0m\n' "$*" >&2; exit 1; }

# ---------- перевірки ----------
command -v dotnet >/dev/null || die ".NET SDK 8 не знайдено (https://dotnet.microsoft.com/download/dotnet/8.0)"
dotnet --list-sdks | grep -q '^8\.' || die "Потрібен .NET SDK 8.x (dotnet --list-sdks)"
command -v java   >/dev/null || die "JDK 17 не знайдено"
command -v curl   >/dev/null || die "curl не знайдено"
command -v python3 >/dev/null || die "python3 не знайдено"

ANDROID_HOME="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Android/Sdk}}"
[ -d "$ANDROID_HOME" ] || die "Android SDK не знайдено. Встанови його й задай ANDROID_HOME (див. README)."
export ANDROID_HOME ANDROID_SDK_ROOT="$ANDROID_HOME"

NDK="${ANDROID_NDK_HOME:-${ANDROID_NDK_LATEST_HOME:-}}"
if [ -z "$NDK" ] || [ ! -d "$NDK" ]; then
  NDK="$(ls -d "$ANDROID_HOME"/ndk/*/ 2>/dev/null | sort -V | tail -n1 || true)"
  NDK="${NDK%/}"
fi
[ -n "$NDK" ] && [ -d "$NDK" ] || die "Android NDK не знайдено (sdkmanager \"ndk;26.3.11579264\")"
TOOLCHAIN="$NDK/toolchains/llvm/prebuilt/linux-x86_64"
[ -x "$TOOLCHAIN/bin/aarch64-linux-android24-clang" ] || die "У NDK немає $TOOLCHAIN/bin/aarch64-linux-android24-clang (потрібен Linux x86_64 NDK)"
echo "Android SDK: $ANDROID_HOME"
echo "Android NDK: $NDK"
echo "raylib tag : $RAYLIB_TAG"

# ---------- 1. вихідники raylib ----------
say "1/5  raylib $RAYLIB_TAG (вихідники)"
if [ ! -f "$ROOT/third_party/raylib/src/rcore.c" ]; then
  mkdir -p "$ROOT/third_party"
  curl -fL "https://github.com/raysan5/raylib/archive/refs/tags/${RAYLIB_TAG}.tar.gz" -o "$ROOT/third_party/raylib.tar.gz"
  rm -rf "$ROOT/third_party/raylib" "$ROOT/third_party/raylib-${RAYLIB_TAG}"
  tar -xzf "$ROOT/third_party/raylib.tar.gz" -C "$ROOT/third_party"
  mv "$ROOT/third_party/raylib-${RAYLIB_TAG}" "$ROOT/third_party/raylib"
  rm -f "$ROOT/third_party/raylib.tar.gz"
else
  echo "уже є third_party/raylib"
fi

# ---------- 2. моделі й шрифт -> assets APK ----------
say "2/5  моделі, текстури (вбудовані в .glb), шрифт -> assets APK"
python3 "$ROOT/tools/sync_assets.py"

# ---------- 3. C#-гра -> libcaretaker.so (NativeAOT) ----------
say "3/5  C# -> NativeAOT (linux-bionic-arm64)"
rm -rf "$ROOT/build/dotnet"
dotnet publish "$ROOT/android/dotnet/Caretaker.Android.csproj" -c Release -r linux-bionic-arm64 \
  -p:PublishAotUsingRuntimePack=false \
  -p:CppCompilerAndLinker="$TOOLCHAIN/bin/aarch64-linux-android24-clang" \
  -p:SysRoot="$TOOLCHAIN/sysroot" \
  -p:ObjCopyName="$TOOLCHAIN/bin/llvm-objcopy" \
  -p:LinkerFlavor=lld \
  -o "$ROOT/build/dotnet"

SO="$(find "$ROOT/build/dotnet" -maxdepth 1 \( -name 'caretaker.so' -o -name 'libcaretaker.so' \) | head -n1)"
[ -n "$SO" ] || die "NativeAOT не створив caretaker.so (дивись вивід dotnet publish вище)"
mkdir -p "$ROOT/android/app/src/main/jniLibs/arm64-v8a"
cp "$SO" "$ROOT/android/app/src/main/jniLibs/arm64-v8a/libcaretaker.so"
echo "залежності libcaretaker.so:"; "$TOOLCHAIN/bin/llvm-readelf" -d "$SO" | grep NEEDED || true

# ---------- 4. APK ----------
say "4/5  Gradle -> APK ($BUILD_TYPE)"
cd "$ROOT/android"
echo "sdk.dir=$ANDROID_HOME" > local.properties
if [ -x ./gradlew ]; then GRADLE=./gradlew; else command -v gradle >/dev/null || die "Не знайдено gradle (потрібен 8.7+) і немає gradlew"; GRADLE=gradle; fi
TASK=":app:assembleRelease"; [ "$BUILD_TYPE" = "debug" ] && TASK=":app:assembleDebug"
"$GRADLE" "$TASK" -PraylibDir="$ROOT/third_party/raylib" --no-daemon

# ---------- 5. результат ----------
say "5/5  результат"
mkdir -p "$ROOT/dist"
APK="$(find "$ROOT/android/app/build/outputs/apk" -name '*.apk' | head -n1)"
[ -n "$APK" ] || die "APK не знайдено"
cp "$APK" "$ROOT/dist/TheCaretaker.apk"
ls -lh "$ROOT/dist/TheCaretaker.apk"
echo
echo "Готово: dist/TheCaretaker.apk"
echo "Встановлення:  adb install -r dist/TheCaretaker.apk   (або скопіюй файл на телефон)"
