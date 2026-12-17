/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_MEMORY_H
#define THERMOBOT_MEMORY_H
/* 16 bins for two independent 4-bit output levels, quantized by >>2.
 * Counts and sums describe observations, not rewards or commands.
 * At 255 observations the older sufficient statistics are halved. */
struct association {
    unsigned int count;
    int sum0, sum1, sum_comfort;
};
struct sensor_memory {
    unsigned int samples, nonzero, occupied;
    struct association bins[16];
};
static inline void memory_reset(volatile struct sensor_memory *m){
    m->samples=0;m->nonzero=0;m->occupied=0;
    for(unsigned int i=0;i<16;i++){
        m->bins[i].count=0;m->bins[i].sum0=0;
        m->bins[i].sum1=0;m->bins[i].sum_comfort=0;
    }
}
static inline unsigned int memory_index(unsigned int a,unsigned int b){
    return ((a>>2)&3u)|(((b>>2)&3u)<<2);
}
static inline void memory_observe(volatile struct sensor_memory *m,
    unsigned int a,unsigned int b,int delta0,int delta1,int dc){
    volatile struct association *cell=&m->bins[memory_index(a,b)];
    if(cell->count==0)m->occupied++;
    if(cell->count>=255){
        cell->count>>=1;
        cell->sum0/=2;cell->sum1/=2;cell->sum_comfort/=2;
    }
    cell->count++;
    cell->sum0+=delta0;cell->sum1+=delta1;cell->sum_comfort+=dc;
    m->samples++;
    if(delta0||delta1)m->nonzero++;
}
#endif
