#include <jni.h>
#include <android/log.h>
#include <linux/limits.h>
#include <dlfcn.h>
#include <hostfxr.h>
#include <unistd.h>
#include <stdio.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdlib.h>
#include <string.h>
#include <fcntl.h>
#include <errno.h>
#include <stdatomic.h>
#include "libnethost.h"
#include <android/looper.h>

#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, __FILE_NAME__, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, __FILE_NAME__, __VA_ARGS__)

static atomic_int game_screen = -1;
static atomic_bool keyboard_requested;
static atomic_bool inventory_visible;
static atomic_int aim_target;
static atomic_uint world_input_tick;
static atomic_bool touch_crouch;
static atomic_bool russian_ui;
static pthread_mutex_t hud_bounds_lock = PTHREAD_MUTEX_INITIALIZER;
static double hotbar_bounds[4];
static double minimap_bounds[4];
static atomic_bool map_requested;
static atomic_bool background_save_requested;
static atomic_bool app_backgrounded;
static atomic_bool surface_gone;
static pthread_mutex_t foreground_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t foreground_changed = PTHREAD_COND_INITIALIZER;
static atomic_int reduce_view_requested;
static pthread_mutex_t open_target_lock = PTHREAD_MUTEX_INITIALIZER;
static char open_target[PATH_MAX];

JNIEXPORT void vsmobile_clear_minimap(void) {
    pthread_mutex_lock(&hud_bounds_lock);
    minimap_bounds[2] = 0;
    atomic_store(&map_requested, false);
    pthread_mutex_unlock(&hud_bounds_lock);
}

JNIEXPORT void vsmobile_set_screen(int screen) {
    atomic_store(&game_screen, screen);
    if (screen != 1) atomic_store(&reduce_view_requested, 0);
    atomic_store(&background_save_requested, false);
    atomic_store(&keyboard_requested, false);
    atomic_store(&inventory_visible, false);
    atomic_store(&aim_target, 0);
    atomic_store(&touch_crouch, false);
    pthread_mutex_lock(&hud_bounds_lock);
    hotbar_bounds[2] = 0;
    pthread_mutex_unlock(&hud_bounds_lock);
    vsmobile_clear_minimap();
}

JNIEXPORT jboolean JNICALL
Java_git_artdeell_dnbootstrap_MainActivity_isWorldRunning(JNIEnv *env, jclass type) {
    return atomic_load(&game_screen) == 1;
}

JNIEXPORT void JNICALL
Java_git_artdeell_dnbootstrap_MainActivity_requestMemoryRelief(JNIEnv *env, jclass type,
                                                              jboolean trim, jboolean save) {
    if (atomic_load(&game_screen) != 1) return;
    if (save) atomic_store(&reduce_view_requested, 2);
    else if (trim) {
        int none = 0;
        atomic_compare_exchange_strong(&reduce_view_requested, &none, 1);
    }
    if (save) atomic_store(&background_save_requested, true);
}

JNIEXPORT int vsmobile_take_view_reduction(void) {
    return atomic_exchange(&reduce_view_requested, 0);
}

JNIEXPORT void JNICALL
Java_git_artdeell_dnbootstrap_MainActivity_setAppBackgrounded(JNIEnv *env, jclass type, jboolean backgrounded) {
    pthread_mutex_lock(&foreground_lock);
    if (backgrounded && !atomic_load(&app_backgrounded) && atomic_load(&game_screen) == 1)
        atomic_store(&background_save_requested, true);
    atomic_store(&app_backgrounded, backgrounded != JNI_FALSE);
    pthread_cond_broadcast(&foreground_changed);
    pthread_mutex_unlock(&foreground_lock);
}

JNIEXPORT void JNICALL
Java_git_artdeell_dnbootstrap_NativeSurfaceListener_setSurfaceGone(JNIEnv *env, jclass type, jboolean gone) {
    pthread_mutex_lock(&foreground_lock);
    atomic_store(&surface_gone, gone != JNI_FALSE);
    pthread_cond_broadcast(&foreground_changed);
    pthread_mutex_unlock(&foreground_lock);
}

JNIEXPORT int vsmobile_is_backgrounded(void) {
    return atomic_load(&app_backgrounded);
}

static bool can_park_renderer(void) {
    // Surface destruction needs one more swap to detach the window EGL surface.
    return atomic_load(&app_backgrounded) && atomic_load(&surface_gone);
}

JNIEXPORT int vsmobile_worker_idle_delay(int milliseconds) {
    return can_park_renderer() && milliseconds < 40 ? 40 : milliseconds;
}

JNIEXPORT void vsmobile_wait_for_client_work(void) {
    if (!atomic_load(&app_backgrounded)) return;
    pthread_mutex_lock(&foreground_lock);
    while (atomic_load(&app_backgrounded)) pthread_cond_wait(&foreground_changed, &foreground_lock);
    pthread_mutex_unlock(&foreground_lock);
}

JNIEXPORT int vsmobile_wait_for_foreground(void) {
    if (!can_park_renderer()) return 0;

    typedef void (*audio_device_proc)(void *);
    void *audio = dlopen("libopenal.so", RTLD_NOW | RTLD_NOLOAD);
    void *device = NULL;
    audio_device_proc resume_audio = NULL;
    if (audio) {
        void *(*current_context)(void) = dlsym(audio, "alcGetCurrentContext");
        void *(*context_device)(void *) = dlsym(audio, "alcGetContextsDevice");
        void *(*get_proc)(void *, const char *) = dlsym(audio, "alcGetProcAddress");
        void *context = current_context ? current_context() : NULL;
        device = context && context_device ? context_device(context) : NULL;
        if (device && get_proc) {
            audio_device_proc pause_audio = (audio_device_proc)get_proc(device, "alcDevicePauseSOFT");
            resume_audio = (audio_device_proc)get_proc(device, "alcDeviceResumeSOFT");
            if (pause_audio && resume_audio) pause_audio(device);
            else resume_audio = NULL;
        }
    }

    pthread_mutex_lock(&foreground_lock);
    while (can_park_renderer()) pthread_cond_wait(&foreground_changed, &foreground_lock);
    pthread_mutex_unlock(&foreground_lock);

    if (resume_audio) resume_audio(device);
    if (audio) dlclose(audio);
    return 1;
}

JNIEXPORT int vsmobile_take_background_save(void) {
    return atomic_exchange(&background_save_requested, false);
}

JNIEXPORT void vsmobile_request_keyboard(void) {
    atomic_store(&keyboard_requested, true);
}

JNIEXPORT void vsmobile_open_target(const char *target) {
    if (target == NULL || strlen(target) >= sizeof(open_target)) return;
    pthread_mutex_lock(&open_target_lock);
    strcpy(open_target, target);
    pthread_mutex_unlock(&open_target_lock);
}

JNIEXPORT jstring JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_takeOpenTarget(JNIEnv *env, jclass type) {
    pthread_mutex_lock(&open_target_lock);
    jstring result = open_target[0] ? (*env)->NewStringUTF(env, open_target) : NULL;
    open_target[0] = '\0';
    pthread_mutex_unlock(&open_target_lock);
    return result;
}

JNIEXPORT void vsmobile_set_inventory(int visible) {
    atomic_store(&inventory_visible, visible != 0);
}

JNIEXPORT void vsmobile_set_aim_target(int target) {
    atomic_store(&aim_target, target);
}

JNIEXPORT void vsmobile_world_input_processed(void) {
    atomic_fetch_add(&world_input_tick, 1);
}

JNIEXPORT int vsmobile_get_touch_crouch(void) {
    return atomic_load(&touch_crouch);
}

JNIEXPORT void vsmobile_set_language(const char *locale) {
    atomic_store(&russian_ui, locale != NULL && strcmp(locale, "ru") == 0);
}

JNIEXPORT jboolean JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_isRussianUi(JNIEnv *env, jclass type) {
    return atomic_load(&russian_ui);
}

JNIEXPORT void JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_setTouchCrouch(JNIEnv *env, jclass type, jboolean active) {
    atomic_store(&touch_crouch, active != JNI_FALSE);
}

JNIEXPORT void vsmobile_set_hotbar(double x, double y, double width, double height) {
    pthread_mutex_lock(&hud_bounds_lock);
    hotbar_bounds[0] = x;
    hotbar_bounds[1] = y;
    hotbar_bounds[2] = width;
    hotbar_bounds[3] = height;
    pthread_mutex_unlock(&hud_bounds_lock);
}

JNIEXPORT void vsmobile_set_minimap(double x, double y, double width, double height) {
    pthread_mutex_lock(&hud_bounds_lock);
    minimap_bounds[0] = x;
    minimap_bounds[1] = y;
    minimap_bounds[2] = width;
    minimap_bounds[3] = height;
    pthread_mutex_unlock(&hud_bounds_lock);
}

JNIEXPORT int vsmobile_take_map_request(void) {
    return atomic_exchange(&map_requested, false);
}

JNIEXPORT jboolean JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_hitMinimap(JNIEnv *env, jclass type,
                                                           jfloat x, jfloat y, jboolean open) {
    pthread_mutex_lock(&hud_bounds_lock);
    double dx = x - minimap_bounds[0], dy = y - minimap_bounds[1];
    bool hit = dx >= 0 && dx < minimap_bounds[2] && dy >= 0 && dy < minimap_bounds[3];
    if (hit && open) atomic_store(&map_requested, true);
    pthread_mutex_unlock(&hud_bounds_lock);
    return hit;
}

JNIEXPORT jint JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_readGameScreen(JNIEnv *env, jclass type) {
    int screen = atomic_load(&game_screen);
    return screen == 1 && atomic_load(&inventory_visible) ? 2 : screen;
}

JNIEXPORT jboolean JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_takeKeyboardRequest(JNIEnv *env, jclass type) {
    return atomic_exchange(&keyboard_requested, false);
}

JNIEXPORT jint JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_aimTarget(JNIEnv *env, jclass type) {
    return atomic_load(&aim_target);
}

JNIEXPORT jint JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_worldInputTick(JNIEnv *env, jclass type) {
    return (jint)atomic_load(&world_input_tick);
}

JNIEXPORT jint JNICALL
Java_git_artdeell_dnbootstrap_input_ControlLayout_hotbarSlot(JNIEnv *env, jclass type, jfloat x, jfloat y) {
    int slot = -1;
    pthread_mutex_lock(&hud_bounds_lock);
    double dx = x - hotbar_bounds[0], dy = y - hotbar_bounds[1];
    if (dx >= 0 && dx < hotbar_bounds[2] && dy >= 0 && dy < hotbar_bounds[3]) {
        slot = (int)(dx * 10 / hotbar_bounds[2]);
    }
    pthread_mutex_unlock(&hud_bounds_lock);
    return slot;
}

//
// Created by maks on 14.12.2025.
//

static void init_logger(const char *log_path) {

    int logfd = open(log_path, O_CREAT | O_WRONLY | O_TRUNC | O_CLOEXEC, 0600);
    if(logfd == -1) {
        LOGI("Failed to set up logger: %s", strerror(errno));
        return;
    }
    //pipe(pipefd);
    dup2(logfd, 1);
    dup2(logfd, 2);
    close(logfd);

    setvbuf(stdout, NULL, _IOLBF, 4096);
    setvbuf(stderr, NULL, _IONBF, 0);
}


static int dnb_find_hostfxr(const char* dotnet_root, char_t path_buf[PATH_MAX]) {
    struct get_hostfxr_parameters parameters = {
            .assembly_path = NULL,
            .dotnet_root = dotnet_root
    };
    parameters.size = sizeof(parameters);

    size_t path_size = sizeof(char_t[PATH_MAX]) / sizeof(char_t);

    int result = get_hostfxr_path(path_buf, &path_size, &parameters);

    return result;
}

static int dnb_run_v2(void* hostfxr_ptr, const char* dotnetRoot, const char *entry) {
    hostfxr_main_startupinfo_fn main_startupinfo_fn = dlsym(hostfxr_ptr, "hostfxr_main_startupinfo");
    if (main_startupinfo_fn == NULL) {
        LOGE("Missing runtime entry point: %s", dlerror());
        return 1;
    }
    setenv("LIBGL_EGL", "libEGL_angle.so", 0);
    char hostPath[PATH_MAX];
    snprintf(hostPath, PATH_MAX, "%s/%s", dotnetRoot, "dotnet");
    char appPath[PATH_MAX];
    snprintf(appPath, PATH_MAX, "%s/%s", dotnetRoot, "dotnet.dll");

    const char* argv[] = { hostPath, entry };
    const int argc = 2;

    LOGI("dotnetRoot: %s appPath: %s", dotnetRoot, appPath);
    pthread_setname_np(pthread_self(), "dnb main thread");
    int rc = main_startupinfo_fn(argc, argv, hostPath, dotnetRoot, appPath);
    LOGI("hostfxr done: %x", rc);
    return rc;
}

__attribute((used)) void dnb_main(JavaVM *vm, jobject instance) {
    JNIEnv *env;
    (*vm)->AttachCurrentThread(vm, &env, NULL);
    jclass activityClass = (*env)->GetObjectClass(env, instance);
    jmethodID kickstartMthod = (*env)->GetMethodID(env, activityClass, "kickstart", "()V");
    (*env)->CallVoidMethod(env, instance, kickstartMthod);

}

JNIEXPORT jint JNICALL
Java_git_artdeell_dnbootstrap_MainActivity_runDotnet(JNIEnv *env, jobject thiz,
                                                     jstring dotnetRoot, jstring vsDir, jstring logPath, jstring entryName) {

    const char *log_path = (*env)->GetStringUTFChars(env, logPath, NULL);
    if (log_path == NULL) return 1;
    init_logger(log_path);
    (*env)->ReleaseStringUTFChars(env, logPath, log_path);

    char_t path_buf[PATH_MAX];
    const char* dotnet_root = (*env)->GetStringUTFChars(env, dotnetRoot, NULL);
    if (dotnet_root == NULL) return 1;
    uint32_t result = dnb_find_hostfxr(dotnet_root, path_buf);

    if (result != 0) {
        LOGE("Cannot find hostfxr: %x", result);
        (*env)->ReleaseStringUTFChars(env, dotnetRoot, dotnet_root);
        return (jint)result;
    }

    void *hostfxr_ptr = dlopen(path_buf, RTLD_NOW);
    if (hostfxr_ptr == NULL) {
        LOGE("Cannot load hostfxr: %s", dlerror());
        (*env)->ReleaseStringUTFChars(env, dotnetRoot, dotnet_root);
        return 1;
    }
    const char *vs_dir = (*env)->GetStringUTFChars(env, vsDir, NULL);
    int exit_code = 1;
    if (vs_dir != NULL) {
        int entered = chdir(vs_dir);
        (*env)->ReleaseStringUTFChars(env, vsDir, vs_dir);
        if (entered == 0) {
            const char *entry = (*env)->GetStringUTFChars(env, entryName, NULL);
            if (entry != NULL) {
                exit_code = dnb_run_v2(hostfxr_ptr, dotnet_root, entry);
                (*env)->ReleaseStringUTFChars(env, entryName, entry);
            }
        } else LOGE("Cannot open game directory: %s", strerror(errno));
    }
    (*env)->ReleaseStringUTFChars(env, dotnetRoot, dotnet_root);
    return exit_code;
}
