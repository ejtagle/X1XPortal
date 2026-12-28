/* Import dispatcher for widevinecdm.dll: every imported API lands here.
   (System V C; the thunk in wvimports.S already saved the Windows args.) */
#include <stdint.h>
#include "wvimports.h"

extern const char *wv_names[WV_IMPORT_COUNT];
extern uint64_t wv_args[5];
extern void kputs(const char *);
extern void kputc(char);
extern void kputh(uint64_t v, int digits);

static unsigned char wv_seen[WV_IMPORT_COUNT];

uint64_t wv_dispatch(uint64_t idx, uint64_t *args)
{
    (void)args;
    if (idx < WV_IMPORT_COUNT && !wv_seen[idx]) {
        wv_seen[idx] = 1;
        kputs("[api] ");
        kputs(wv_names[idx]);
        kputc('\n');
    }
    return 0;
}
