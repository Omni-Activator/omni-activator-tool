#include "platform.h"
/* Fallback host for jailbreaks with SSH but no Substrate/ElleKit tweak loader.
 * CoreFoundation submits the same system alert to SpringBoard. This executable
 * does not inject into any process and never changes activation/setup flags. */
static void host_error(const char *token, const char *message) {
    if (!message || strlen(token) != 32) return;
    for (int i = 0; i < 32; ++i)
        if (!((token[i] >= '0' && token[i] <= '9') || (token[i] >= 'a' && token[i] <= 'f'))) return;
    char path[256];
    snprintf(path, sizeof(path), V_STATE "/%s.error", token);
    VFile file = fopen(path, "w");
    if (file) { fwrite(message, 1, strlen(message), file); fclose(file); }
}
int main(int argc, char **argv) {
    if (argc != 3) return 2;
    void *library = dlopen(argv[1], 2);
    if (!library) { host_error(argv[2], dlerror()); return 3; }
    int (*show)(const char *) = (int (*)(const char *))dlsym(library, "VeronicaShowCompletion");
    if (!show) { host_error(argv[2], "VeronicaShowCompletion export is missing"); return 4; }
    return show(argv[2]);
}
