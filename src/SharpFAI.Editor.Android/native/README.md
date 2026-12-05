# Android native libraries

`arm64-v8a/libopenal.so` is an Android arm64 build of OpenAL Soft 1.25.2 using the OpenSL ES backend.

Build inputs:

- NDK 27.2.12479018
- Android API 24
- OpenAL Soft source tag 1.25.2

Configure command:

```powershell
cmake -S openal-soft-1.25.2 -B openal-build -G Ninja `
  -DCMAKE_MAKE_PROGRAM="$env:ANDROID_HOME\cmake\3.22.1\bin\ninja.exe" `
  -DCMAKE_TOOLCHAIN_FILE="$env:ANDROID_HOME\ndk\27.2.12479018\build\cmake\android.toolchain.cmake" `
  -DANDROID_ABI=arm64-v8a `
  -DANDROID_PLATFORM=android-24 `
  -DCMAKE_BUILD_TYPE=Release `
  -DALSOFT_UTILS=OFF `
  -DALSOFT_EXAMPLES=OFF `
  -DALSOFT_TESTS=OFF `
  -DALSOFT_BACKEND_OPENSL=ON `
  -DALSOFT_REQUIRE_OPENSL=ON
cmake --build openal-build --target OpenAL
llvm-strip --strip-unneeded openal-build/libopenal.so
```

The library is distributed under the terms in `OPENAL-SOFT-COPYING.txt`.
