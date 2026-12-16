#include "abi.h"

typedef const void *CFRef;
typedef long CFIndex;
typedef unsigned long CFOptionFlags;
typedef int SInt32;
static void *foundation;
static CFRef (*make_string)(CFRef, const char *, unsigned int);
static void *(*make_dictionary)(CFRef, CFIndex, const void *, const void *);
static void (*set_value)(void *, const void *, const void *);
static CFRef (*make_notification)(CFRef, double, CFOptionFlags, SInt32 *, CFRef);
static SInt32 (*receive_response)(CFRef, double, CFOptionFlags *);
static void (*release_ref)(CFRef);
static CFRef *header_key, *message_key, *button_key;
static const void *key_callbacks, *value_callbacks;

__attribute__((visibility("default"))) int VeronicaNoticeSelfTest(void) {
    foundation = dlopen("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", RTLD_NOW);
    if (!foundation) return 10;
    make_string = dlsym(foundation, "CFStringCreateWithCString");
    make_dictionary = dlsym(foundation, "CFDictionaryCreateMutable");
    set_value = dlsym(foundation, "CFDictionarySetValue");
    make_notification = dlsym(foundation, "CFUserNotificationCreate");
    receive_response = dlsym(foundation, "CFUserNotificationReceiveResponse");
    release_ref = dlsym(foundation, "CFRelease");
    header_key = dlsym(foundation, "kCFUserNotificationAlertHeaderKey");
    message_key = dlsym(foundation, "kCFUserNotificationAlertMessageKey");
    button_key = dlsym(foundation, "kCFUserNotificationDefaultButtonTitleKey");
    key_callbacks = dlsym(foundation, "kCFTypeDictionaryKeyCallBacks");
    value_callbacks = dlsym(foundation, "kCFTypeDictionaryValueCallBacks");
    return make_string && make_dictionary && set_value && make_notification && receive_response && release_ref &&
        header_key && message_key && button_key && key_callbacks && value_callbacks ? 0 : 11;
}

static int valid_id(const char *id) {
    if (!id || strlen(id) != 32) return 0;
    for (int i = 0; i < 32; i++)
        if (!((id[i] >= '0' && id[i] <= '9') || (id[i] >= 'a' && id[i] <= 'f'))) return 0;
    return 1;
}

static int status(const char *id, const char *value) {
    char path[256], temporary[256];
    snprintf(path, sizeof(path), NOTICE_ROOT "/operations/%s.status", id);
    snprintf(temporary, sizeof(temporary), NOTICE_ROOT "/operations/%s.status.tmp", id);
    int fd = open(temporary, 0x0001 | 0x0200 | 0x0400, 0600);
    if (fd < 0) return -1;
    size_t length = strlen(value);
    long written = write(fd, value, length);
    int closed = close(fd);
    if (written != (long)length || closed != 0) return -1;
    return rename(temporary, path);
}

__attribute__((visibility("default"))) int VeronicaPresentCompletion(const char *id, int preview) {
    if (!valid_id(id)) return 20;
    int loaded = VeronicaNoticeSelfTest();
    if (loaded) { status(id, "error:framework"); return loaded; }
    CFRef title = make_string(0, "OmniActivator", 0x08000100);
    CFRef message = make_string(0, preview ?
        "هذا اختبار لإشعار OmniActivator. لم يتم تشغيل عملية التفعيل." :
        "اكتملت العملية بنجاح.\nأكمل إعداد الآيفون (Setup) يدوياً.", 0x08000100);
    CFRef button = make_string(0, "حسناً", 0x08000100);
    void *dictionary = make_dictionary(0, 3, key_callbacks, value_callbacks);
    if (!title || !message || !button || !dictionary) { status(id, "error:allocation"); return 21; }
    set_value(dictionary, *header_key, title);
    set_value(dictionary, *message_key, message);
    set_value(dictionary, *button_key, button);
    CFRef notification = 0;
    SInt32 error = 0;
    for (int attempt = 0; attempt < 15 && !notification; attempt++) {
        notification = make_notification(0, preview ? 20.0 : 180.0, 2, &error, dictionary);
        if (!notification) sleep(2);
    }
    release_ref(dictionary); release_ref(title); release_ref(message); release_ref(button);
    if (!notification || error) { status(id, "error:notification"); return 22; }
    status(id, "accepted");
    CFOptionFlags response = 0;
    SInt32 received = receive_response(notification, preview ? 20.0 : 180.0, &response);
    status(id, received == 0 && (response & 3) == 0 ? "acknowledged" : "expired");
    release_ref(notification);
    return 0;
}
