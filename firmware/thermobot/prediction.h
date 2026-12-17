/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_PREDICTION_H
#define THERMOBOT_PREDICTION_H
#include "memory.h"
/* No hardware multiply/divide or compiler runtime required. */
static inline int signed_mean(int sum,unsigned int n){
    if(!n)return 0;
    unsigned int x=sum<0?(unsigned int)(-sum):(unsigned int)sum;
    unsigned int q=0;
    // |sum| <= 255 * 1023; 18 bits suffice for every valid bin.
    for(int bit=17;bit>=0;bit--){
        if((x>>bit)>=n){x-=n<<bit;q|=1u<<bit;}
    }
    return sum<0?-(int)q:(int)q;
}
static inline unsigned int predict(const volatile struct sensor_memory *m,
    unsigned int a,unsigned int b,int p[3]){
    const volatile struct association *c=&m->bins[memory_index(a,b)];
    unsigned int n=c->count;
    p[0]=signed_mean(c->sum0,n);p[1]=signed_mean(c->sum1,n);
    p[2]=signed_mean(c->sum_comfort,n);
    return n!=0;
}
struct prediction_stats {
    unsigned int scored,cold,error[3],baseline[3];
    int last[3];
};
/* Publish only complete updates: host can stop the CPU at arbitrary instructions. */
struct prediction_report {
    unsigned int active;
    struct prediction_stats slot[2];
};
static inline unsigned int magnitude(int x){return x<0?(unsigned int)(-x):(unsigned int)x;}
static inline void prediction_reset(volatile struct prediction_report *r){
    r->active=0;
    for(unsigned int k=0;k<2;k++){
        r->slot[k].scored=0;r->slot[k].cold=0;
        for(unsigned int i=0;i<3;i++){
            r->slot[k].error[i]=0;r->slot[k].baseline[i]=0;r->slot[k].last[i]=0;
        }
    }
}
static inline void prediction_score(volatile struct prediction_report *r,unsigned int known,
    const int p[3],int d0,int d1,int dc){
    unsigned int a=r->active,b=a^1u;
    const volatile struct prediction_stats *old=&r->slot[a];
    volatile struct prediction_stats *next=&r->slot[b];
    int d[3]={d0,d1,dc};
    next->scored=old->scored+known;next->cold=old->cold+(known==0);
    for(unsigned int i=0;i<3;i++){
        next->error[i]=old->error[i]+(known?magnitude(d[i]-p[i]):0);
        next->baseline[i]=old->baseline[i]+(known?magnitude(d[i]):0);
        next->last[i]=p[i];
    }
    r->active=b;
}
#endif
