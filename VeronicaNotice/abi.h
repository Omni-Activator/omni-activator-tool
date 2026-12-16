#ifndef VERONICA_ABI_H
#define VERONICA_ABI_H
typedef __SIZE_TYPE__ size_t;
extern void *dlopen(const char *, int);
extern void *dlsym(void *, const char *);
extern int dlclose(void *);
extern unsigned int sleep(unsigned int);
extern int open(const char *, int, ...);
extern long write(int, const void *, size_t);
extern int close(int);
extern int rename(const char *, const char *);
extern int snprintf(char *, size_t, const char *, ...);
extern size_t strlen(const char *);
extern int strcmp(const char *, const char *);
#define NOTICE_ROOT "/private/var/root/Library/VeronicaUnlocker"
#define RTLD_NOW 2
#endif
