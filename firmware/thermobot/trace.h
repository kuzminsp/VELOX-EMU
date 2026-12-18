/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_TRACE_H
#define THERMOBOT_TRACE_H
#include "surprise.h"
/* Truncated replacing eligibility history. Newest entry first.
 * Decay factor 1/2 per accepted transition, at most six past transitions.
 * Clear on surprise and before non-greedy actions (Watkins-style cutoff).
 * Not a learned macro-action or an exact dense Q(lambda) implementation. */
#define TRACE_DEPTH 6u
struct trace_memory {
    unsigned int propagated,positive,negative,clears,used,max_used;
    unsigned short key[TRACE_DEPTH];
};
static inline void trace_reset(volatile struct trace_memory *t){
    t->propagated=t->positive=t->negative=t->clears=t->used=t->max_used=0;
    for(unsigned int i=0;i<TRACE_DEPTH;i++)t->key[i]=0;
}
static inline void trace_clear(volatile struct trace_memory *t){
    if(t->used)t->clears++;
    t->used=0;
}
static inline void trace_update(volatile struct trace_memory *t,
    volatile struct avoid_memory *m,unsigned int state,unsigned int action,
    unsigned int next,int thermal,int proximity,unsigned int near,unsigned int fast){
    unsigned int key=(state<<4)|action;
    int error=thermal+proximity+(avoid_best(m,next)*7)/8-m->q[state][action];
    avoid_update_rate(m,state,action,next,thermal,proximity,near,1,fast?2:4);
    /* All updates use the same pre-update TD error. Do not double-update
     * current key. Past keys are unique within the retained history. */
    int correction=fast?error/2:error/4;
    for(unsigned int i=0;i<t->used;i++){
        correction/=2;
        unsigned int k=t->key[i];
        if(k==key||!correction)continue;
        unsigned int s=k>>4,a=k&15u;
        int old=m->q[s][a],q=old+correction;
        if(q>TD_LIMIT)q=TD_LIMIT;
        if(q<-TD_LIMIT)q=-TD_LIMIT;
        if(q!=old){
            m->q[s][a]=(short)q;t->propagated++;
            if(q>old)t->positive++;else t->negative++;
        }
    }
    /* Keep one occurrence of each key, most recent first. */
    unsigned int n=t->used;
    for(unsigned int i=0;i<n;i++)if(t->key[i]==key){
        for(unsigned int j=i+1;j<n;j++)t->key[j-1]=t->key[j];
        n--;break;
    }
    if(n==TRACE_DEPTH)n--;
    for(unsigned int i=n;i>0;i--)t->key[i]=t->key[i-1];
    t->key[0]=(unsigned short)key;t->used=n+1;
    if(t->used>t->max_used)t->max_used=t->used;
}
#endif
