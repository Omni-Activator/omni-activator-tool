#include "abi.h"
int main(int argc, char **argv) {
    void *library = dlopen(NOTICE_ROOT "/VeronicaNotice.dylib", RTLD_NOW);
    if (!library) return 30;
    if (argc == 2 && strcmp(argv[1], "--self-test") == 0) {
        int (*test)(void) = dlsym(library, "VeronicaNoticeSelfTest");
        return test ? test() : 31;
    }
    if (argc != 2 && argc != 3) return 32;
    int preview = argc == 3 && strcmp(argv[2], "--preview") == 0;
    if (argc == 3 && !preview) return 33;
    int (*present)(const char *, int) = dlsym(library, "VeronicaPresentCompletion");
    return present ? present(argv[1], preview) : 34;
}
