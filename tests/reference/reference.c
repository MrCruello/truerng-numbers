/* Prints reference values from the upstream C code (KeccakF-1600-reference.c).
   Build with the sources of https://github.com/waywardgeek/infnoise.
   The output is stored as upstream.txt and compared with the C# port by the tests. */
#include <stdio.h>
#include <string.h>
#include "KeccakF-1600-interface.h"

int main(void) {
    unsigned char st[200], data[64], out[136];
    KeccakInitialize(); KeccakInitializeState(st);
    for (int r = 0; r < 5; r++) {
        for (int i = 0; i < 64; i++) data[i] = (unsigned char)(r * 71 + i * 13);
        KeccakAbsorb(st, data, 8);
        KeccakExtract(st, out, 17);
        printf("K ");
        for (int i = 0; i < 136; i++) printf("%02x", out[i]);
        printf("\n");
    }
    return 0;
}
