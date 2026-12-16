#pragma once
#include <stddef.h>
/* Stable Darwin C ABI declarations; no redistributed Apple SDK is required. */
typedef void *VFile;
typedef void *VThread;
extern VFile fopen(const char *, const char *);
extern size_t fread(void *, size_t, size_t, VFile);
extern size_t fwrite(const void *, size_t, size_t, VFile);
extern int fclose(VFile);
extern int remove(const char *);
extern int snprintf(char *, size_t, const char *, ...);
extern int strcmp(const char *, const char *);
extern size_t strlen(const char *);
extern unsigned int sleep(unsigned int);
extern const char *getprogname(void);
extern int pthread_create(VThread *, const void *, void *(*)(void *), void *);
extern int pthread_detach(VThread);
extern void *dlopen(const char *, int);
extern void *dlsym(void *, const char *);
extern const char *dlerror(void);
#define V_STATE "/private/var/mobile/Library/VeronicaUnlocker"
#define V_EXPORT __attribute__((visibility("default")))
