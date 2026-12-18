/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_PLAN_H
#define THERMOBOT_PLAN_H
#include "trust.h"
/* Eight bytes: preserve 1024-byte static allocation ceiling.
 * Bounded 2x2 beam, receding horizon, no persistent plan or new sensors.
 * Pack two 16-bit counters per word? Instead use two full counters. */
struct plan_memory {unsigned int considered,changed;};
static inline void plan_reset(volatile struct plan_memory *p){p->considered=p->changed=0;}
struct plan_candidate {int score;unsigned int action,temp,range,valid;};
static inline struct plan_candidate plan_predict(
    const volatile struct trust_memory *r,const volatile struct body_memory *b,
    const volatile struct surprise_memory *t,const volatile struct avoid_memory *m,
    unsigned int state,unsigned int temp,unsigned int range,unsigned int a){
    struct plan_candidate v;v.action=a;v.temp=temp;v.range=range;v.valid=0;v.score=m->q[state][a];
    int bonus=0;
    if(t->count[a]>=4&&t->spread[a]<=4&&trust_temp(r,a)>0){
        v.temp=(unsigned int)body_clamp_adc((int)temp+trust_weight(t->mean[a],trust_temp(r,a))/16);
        bonus+=td_reward(temp,v.temp)-td_reward(temp,temp);v.valid=1;
    }
    if(b->range_count[a]>=4&&b->range_spread[a]<=32&&trust_range(r,a)>0){
        v.range=(unsigned int)body_clamp_adc((int)range+trust_weight(b->range_mean[a],trust_range(r,a))/16);
        bonus+=proximity_reward(range,v.range)-proximity_reward(range,range);v.valid=1;
    }
    if(bonus>128)bonus=128;
    if(bonus<-128)bonus=-128;
    v.score+=bonus;return v;
}
/* Select at most two first actions using one-step scores. At each predicted
 * state find the best supported second action. Compare second-step uplift
 * over the existing Q bootstrap, not raw Q twice. Cap uplift to +/-64.
 * Unsupported branches have zero uplift; random/fallback untouched. */
static inline struct choice plan_choose(volatile struct plan_memory *p,
    volatile struct trust_memory *r,volatile struct body_memory *b,
    const volatile struct surprise_memory *t,const volatile struct avoid_memory *m,
    unsigned int state,unsigned int temp,unsigned int range,unsigned int rng,
    unsigned int exploration,unsigned int enabled){
    struct choice c=trust_choose(r,b,t,m,state,temp,range,rng,exploration,2);
    if(c.kind!=2)return c;
    struct plan_candidate first[2]={{0,0,0,0,0},{0,0,0,0,0}};
    first[0].score=first[1].score=-32768;first[0].action=first[1].action=16;
    for(unsigned int i=0;i<16;i++){
        unsigned int a=(i+((rng>>8)&15u))&15u;
        if(!(m->visited[state]&(1u<<a)))continue;
        struct plan_candidate v=plan_predict(r,b,t,m,state,temp,range,a);
        if(v.score>first[0].score){first[1]=first[0];first[0]=v;}
        else if(v.score>first[1].score)first[1]=v;
    }
    unsigned int best=c.selected,branches=0;int score=-32768;
    for(unsigned int j=0;j<2;j++){
        struct plan_candidate v=first[j];
        if(v.action>=16)continue;
        int uplift=0;
        if(v.valid){
            unsigned int next=avoid_state(v.temp,(int)v.temp-(int)temp,v.range);
            int base=avoid_best(m,next),future=-32768;unsigned int supported=0;
            for(unsigned int a=0;a<16;a++){
                if(!(m->visited[next]&(1u<<a)))continue;
                struct plan_candidate n=plan_predict(r,b,t,m,next,v.temp,v.range,a);
                if(n.valid){supported=1;if(n.score>future)future=n.score;}
            }
            if(supported){uplift=(future-base)*7/8;if(uplift>64)uplift=64;if(uplift<-64)uplift=-64;branches++;}
        }
        int value=v.score+uplift;
        if(value>score){score=value;best=v.action;}
    }
    /* Never replace original choice merely because first-step rounding
     * differs. Only a real supported second-step comparison may intervene. */
    if(branches){p->considered++;if(best!=c.selected)p->changed++;
        if(enabled){c.selected=best;c.proposed=best;c.score=score;}}
    return c;
}
#endif
