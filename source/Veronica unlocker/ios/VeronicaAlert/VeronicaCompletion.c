#include "platform.h"

typedef const void *CFRef;
typedef unsigned long CFOptions;
typedef long CFIndex;
typedef int CFResult;
typedef CFRef (*StringCreate)(CFRef, const char *, unsigned int);
typedef CFRef (*DictionaryCreate)(CFRef, const void **, const void **, CFIndex, const void *, const void *);
typedef CFRef (*NotificationCreate)(CFRef, double, CFOptions, CFResult *, CFRef);
typedef CFResult (*NotificationReceive)(CFRef, double, CFOptions *);
typedef void (*Release)(CFRef);

static int valid_token(const char *token) {
    if (!token || strlen(token) != 32) return 0;
    for (int i = 0; i < 32; ++i)
        if (!((token[i] >= '0' && token[i] <= '9') || (token[i] >= 'a' && token[i] <= 'f'))) return 0;
    return 1;
}

static int read_pending(char token[34]) {
    VFile file = fopen(V_STATE "/pending", "r");
    if (!file) return 0;
    size_t count = fread(token, 1, 33, file);
    fclose(file);
    if (count == 33 && token[32] == '\n') count = 32;
    token[count] = 0;
    return count == 32 && valid_token(token);
}

static void status_path(char path[256], const char *token, const char *suffix) {
    snprintf(path, 256, V_STATE "/%s.%s", token, suffix);
}

static void write_status(const char *token, const char *suffix, const char *text) {
    char path[256];
    status_path(path, token, suffix);
    VFile file = fopen(path, "w");
    if (file) { fwrite(text, 1, strlen(text), file); fclose(file); }
}

static int is_test_event(const char *token) {
    char path[256], contents[33];
    status_path(path, token, "test");
    VFile file = fopen(path, "r");
    if (!file) return 0;
    size_t length = fread(contents, 1, 32, file);
    fclose(file);
    contents[length] = 0;
    return length == 32 && !strcmp(contents, token);
}

V_EXPORT int VeronicaShowCompletion(const char *token) {
    if (!valid_token(token)) return 2;
    char pending[34];
    if (!read_pending(pending) || strcmp(pending, token)) return 3;
    char claim[256];
    status_path(claim, token, "claim");
    VFile lock = fopen(claim, "wx");
    if (!lock) return 4; /* Another SpringBoard/helper instance owns this event. */
    fwrite(token, 1, 32, lock);
    fclose(lock);

    void *cf = dlopen("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", 2);
    if (!cf) { write_status(token, "error", "CoreFoundation could not be loaded"); remove(claim); return 5; }
    StringCreate make_string = (StringCreate)dlsym(cf, "CFStringCreateWithCString");
    DictionaryCreate make_dictionary = (DictionaryCreate)dlsym(cf, "CFDictionaryCreate");
    NotificationCreate make_notification = (NotificationCreate)dlsym(cf, "CFUserNotificationCreate");
    NotificationReceive receive = (NotificationReceive)dlsym(cf, "CFUserNotificationReceiveResponse");
    Release release = (Release)dlsym(cf, "CFRelease");
    const void **header = (const void **)dlsym(cf, "kCFUserNotificationAlertHeaderKey");
    const void **message = (const void **)dlsym(cf, "kCFUserNotificationAlertMessageKey");
    const void **button = (const void **)dlsym(cf, "kCFUserNotificationDefaultButtonTitleKey");
    const void **topmost = (const void **)dlsym(cf, "kCFUserNotificationAlertTopMostKey");
    const void **yes = (const void **)dlsym(cf, "kCFBooleanTrue");
    const void **no = (const void **)dlsym(cf, "kCFBooleanFalse");
    if (!make_string || !make_dictionary || !make_notification || !receive || !release || !header || !message || !button || !topmost || !yes || !no) {
        write_status(token, "error", "System notification APIs are unavailable"); remove(claim); return 6;
    }
    void *security = dlopen("/System/Library/Frameworks/Security.framework/Security", 2);
    CFRef (*task_from_self)(CFRef) = security ? (CFRef (*)(CFRef))dlsym(security, "SecTaskCreateFromSelf") : 0;
    CFRef (*task_entitlement)(CFRef, CFRef, CFRef *) = security ? (CFRef (*)(CFRef, CFRef, CFRef *))dlsym(security, "SecTaskCopyValueForEntitlement") : 0;
    if (task_from_self && task_entitlement) {
        CFRef task = task_from_self(0);
        CFRef key = make_string(0, "com.apple.springboard.CFUserNotification", 0x08000100);
        CFRef value = task && key ? task_entitlement(task, key, 0) : 0;
        write_status(token, "permission", value == *yes ? "CFUserNotification permission granted" : "CFUserNotification permission absent");
        if (value) release(value);
        if (key) release(key);
        if (task) release(task);
    }
    void *sbs = dlopen("/System/Library/PrivateFrameworks/SpringBoardServices.framework/SpringBoardServices", 2);
    const void **dont_dismiss = sbs ? (const void **)dlsym(sbs, "SBUserNotificationDontDismissOnUnlock") : 0;
    const void **dismiss_on_lock = sbs ? (const void **)dlsym(sbs, "SBUserNotificationDismissOnLock") : 0;
    const void **allow_in_setup = sbs ? (const void **)dlsym(sbs, "SBUserNotificationAllowInSetupKey") : 0;
    const void **force_modal = sbs ? (const void **)dlsym(sbs, "SBUserNotificationForcesModalAlertAppearance") : 0;
    const void **lock_action = sbs ? (const void **)dlsym(sbs, "SBUserNotificationDisplayActionButtonOnLockScreen") : 0;
    const void **hide_buttons = sbs ? (const void **)dlsym(sbs, "SBUserNotificationHideButtonsInAwayView") : 0;
    const void **lock_dismissal = sbs ? (const void **)dlsym(sbs, "SBUserNotificationAllowLockscreenDismissalKey") : 0;
    CFRef title = make_string(0, "OmniActivator", 0x08000100);
    CFRef body = make_string(0, is_test_event(token)
        ? "Notification test.\nTap OK to confirm this alert is visible."
        : "The operation completed successfully.", 0x08000100);
    CFRef ok = make_string(0, "OK", 0x08000100);
    const void *keys[11] = { *header, *message, *button, *topmost };
    const void *values[11] = { title, body, ok, *yes };
    CFIndex count = 4;
    if (dont_dismiss) { keys[count] = *dont_dismiss; values[count++] = *yes; }
    if (dismiss_on_lock) { keys[count] = *dismiss_on_lock; values[count++] = *no; }
    if (allow_in_setup) { keys[count] = *allow_in_setup; values[count++] = *yes; }
    if (force_modal) { keys[count] = *force_modal; values[count++] = *yes; }
    if (lock_action) { keys[count] = *lock_action; values[count++] = *yes; }
    if (hide_buttons) { keys[count] = *hide_buttons; values[count++] = *no; }
    if (lock_dismissal) { keys[count] = *lock_dismissal; values[count++] = *yes; }
    CFRef dictionary = make_dictionary(0, keys, values, count,
        dlsym(cf, "kCFTypeDictionaryKeyCallBacks"), dlsym(cf, "kCFTypeDictionaryValueCallBacks"));
    CFResult error = 0;
    /* Plain system alert, no logo/icon, no cancel or alternate buttons. */
    CFRef notification = dictionary ? make_notification(0, 0, 3, &error, dictionary) : 0;
    if (!notification || error) {
        write_status(token, "error", "The system notification service rejected the alert");
        if (notification) release(notification);
        if (dictionary) release(dictionary);
        if (title) release(title);
        if (body) release(body);
        if (ok) release(ok);
        remove(claim);
        return 7;
    }
    /* Acceptance by the service is not proof that the alert was visible. */
    write_status(token, "submitted", token);
    if (read_pending(pending) && !strcmp(pending, token)) remove(V_STATE "/pending");
    CFOptions response = 0;
    CFResult received = receive(notification, 0, &response);
    char response_text[96];
    snprintf(response_text, sizeof(response_text), "result=%d response=%lu", received, response);
    write_status(token, "response", response_text);
    if (received == 0 && (response & 3) == 0)
        write_status(token, "ack", token);
    else
        write_status(token, "error", response_text);
    release(notification); release(dictionary); release(title); release(body); release(ok);
    return 0;
}

static void *wait_for_completion(void *unused) {
    (void)unused;
    sleep(5); /* Never block SpringBoard's main thread or its constructor. */
    for (int attempt = 0; attempt < 180; ++attempt) {
        char token[34];
        if (read_pending(token)) { VeronicaShowCompletion(token); return 0; }
        sleep(1);
    }
    return 0;
}

__attribute__((constructor)) static void veronica_loaded(void) {
    const char *process = getprogname();
    if (!process || strcmp(process, "SpringBoard")) return;
    VThread thread;
    if (!pthread_create(&thread, 0, wait_for_completion, 0)) pthread_detach(thread);
}
