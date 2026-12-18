/*
 * main.c — нативний шим між raylib (Android) і C#-грою.
 *
 * raylib (rcore_android.c) сам містить android_main(): він зберігає android_app і викликає звичайну main().
 * Тут main():
 *   1) переходить у приватну папку застосунку (звідти гра читає/пише settings.txt, model_log.txt),
 *   2) завантажує C#-бібліотеку libcaretaker.so (NativeAOT) і викликає її експорт caretaker_main().
 * Моделі та шрифт лежать в APK (assets/) і читаються самим raylib через AAssetManager.
 */
#include <android/log.h>
#include <android_native_app_glue.h>
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#define TAG "Caretaker"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__)

/* Є в raylib >= 4.x; слабке посилання, щоб збірка не падала, якщо ні. */
extern struct android_app *GetAndroidApp(void) __attribute__((weak));

static void enter_private_dir(void)
{
    char buf[512] = {0};
    const char *dir = NULL;

    if (GetAndroidApp) {
        struct android_app *app = GetAndroidApp();
        if (app && app->activity && app->activity->internalDataPath) dir = app->activity->internalDataPath;
    }
    if (!dir) {
        /* запасний варіант: ім'я процесу = ім'я пакета */
        FILE *f = fopen("/proc/self/cmdline", "r");
        char pkg[256] = {0};
        if (f) { size_t n = fread(pkg, 1, sizeof(pkg) - 1, f); (void)n; fclose(f); }
        if (pkg[0]) { snprintf(buf, sizeof(buf), "/data/data/%s/files", pkg); dir = buf; }
    }
    if (dir) {
        if (chdir(dir) != 0) LOGE("chdir(%s) failed", dir);
        setenv("HOME", dir, 1);
        setenv("TMPDIR", dir, 1);
        LOGI("working dir: %s", dir);
    }
}

int main(int argc, char **argv)
{
    (void)argc; (void)argv;
    enter_private_dir();

    void *h = dlopen("libcaretaker.so", RTLD_NOW | RTLD_GLOBAL);
    if (!h) { LOGE("dlopen(libcaretaker.so) failed: %s", dlerror()); return 1; }

    int (*caretaker_main)(void) = (int (*)(void))dlsym(h, "caretaker_main");
    if (!caretaker_main) { LOGE("dlsym(caretaker_main) failed: %s", dlerror()); return 2; }

    LOGI("starting C# game");
    int rc = caretaker_main();
    LOGI("C# game finished, rc=%d", rc);
    return rc;
}
