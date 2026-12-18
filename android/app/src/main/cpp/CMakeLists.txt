cmake_minimum_required(VERSION 3.22.1)
project(caretaker_native C)

# Джерела raylib (папка, де лежить src/rcore.c). Їх кладе build_apk.sh у third_party/raylib.
set(RAYLIB_DIR "" CACHE PATH "Корінь вихідників raylib")
if(NOT EXISTS "${RAYLIB_DIR}/src/rcore.c")
  message(FATAL_ERROR "RAYLIB_DIR='${RAYLIB_DIR}' не містить src/rcore.c. Запусти build_apk.sh (він завантажує raylib) або передай -PraylibDir=...")
endif()
set(RL "${RAYLIB_DIR}/src")

# Нативний бекенд Android беремо з вихідників raylib: рендер GLES 3.0, звук OpenSL ES (miniaudio).
file(GLOB RL_SRC "${RL}/*.c")
list(FILTER RL_SRC EXCLUDE REGEX "rglfw\\.c$")

set(GLUE "${ANDROID_NDK}/sources/android/native_app_glue")

add_library(main SHARED
    main.c
    "${GLUE}/android_native_app_glue.c"
    ${RL_SRC})

target_include_directories(main PRIVATE "${RL}" "${GLUE}")
target_compile_definitions(main PRIVATE PLATFORM_ANDROID GRAPHICS_API_OPENGL_ES3)
target_compile_options(main PRIVATE -w -ffunction-sections -fdata-sections)

# -u ANativeActivity_onCreate: щоб лінкер не викинув точку входу NativeActivity
set_target_properties(main PROPERTIES LINK_FLAGS "-u ANativeActivity_onCreate -Wl,--gc-sections -Wl,--wrap=fopen")
target_link_libraries(main log android EGL GLESv3 OpenSLES dl m)
