/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_AVOID_H
#define THERMOBOT_AVOID_H
#include "td.h"
#define AVOID_STATES 18u
#define AVOID_NEAR 154u
/* 18 observable states: thermal zone x trend x near/far.
 * 288 int16 action values; one visited bit per value, not a byte counter.
 * No simulator contact, pose or geometry information enters this table. */
struct avoid_memory {
    unsigned int updates,occupied,bootstrap_nonzero,near_steps;
    int total_reward,total_thermal,total_proximity,last_reward,last_bootstrap;
    unsigned int last_state,last_action;
    short q[AVOID_STATES][TD_ACTIONS];
    unsigned short visited[AVOID_STATES];
};
static inline unsigned int avoid_state(unsigned int temperature,int delta,unsigned int range){
    return (td_state(temperature,delta)<<1)|(range<AVOID_NEAR);
}
static inline int proximity_risk(unsigned int range){return range<AVOID_NEAR?(int)(AVOID_NEAR-range):0;}
static inline int proximity_reward(unsigned int previous,unsigned int current){
    int old=proximity_risk(previous),now=proximity_risk(current);
    // Potential reduction + sustained discomfort near obstacle, in Q4 units.
    return 2*(old-now)-now/4;
}
static inline void avoid_reset(volatile struct avoid_memory *m){
    m->updates=0;m->occupied=0;m->bootstrap_nonzero=0;m->near_steps=0;
    m->total_reward=0;m->total_thermal=0;m->total_proximity=0;
    m->last_reward=0;m->last_bootstrap=0;m->last_state=0;m->last_action=0;
    for(unsigned int s=0;s<AVOID_STATES;s++){
        m->visited[s]=0;
        for(unsigned int a=0;a<TD_ACTIONS;a++)m->q[s][a]=0;
    }
}
static inline int avoid_best(const volatile struct avoid_memory *m,unsigned int state){
    int best=-TD_LIMIT;unsigned int seen=0,mask=m->visited[state];
    for(unsigned int a=0;a<TD_ACTIONS;a++){
        if((mask&(1u<<a))&&(!seen||m->q[state][a]>best)){
            best=m->q[state][a];seen=1;
        }
    }
    return seen?best:0;
}
static inline void avoid_update_rate(volatile struct avoid_memory *m,unsigned int state,
    unsigned int action,unsigned int next,int thermal,int proximity,unsigned int near,
    unsigned int use_proximity,unsigned int divisor){
    int reward=thermal+(use_proximity?proximity:0);
    int bootstrap=(avoid_best(m,next)*7)/8;
    int old=m->q[state][action],error=reward+bootstrap-old;
    int step=divisor==2?error/2:error/4;if(!step&&error)step=error>0?1:-1;
    int q=old+step;if(q>TD_LIMIT)q=TD_LIMIT;if(q<-TD_LIMIT)q=-TD_LIMIT;
    unsigned int bit=1u<<action;
    if(!(m->visited[state]&bit))m->occupied++;
    m->visited[state]|=(unsigned short)bit;
    m->q[state][action]=(short)q;
    m->last_reward=reward;m->last_bootstrap=bootstrap;
    if(bootstrap)m->bootstrap_nonzero++;
    m->near_steps+=near;m->total_reward+=reward;
    m->total_thermal+=thermal;m->total_proximity+=proximity;m->updates++;
}
static inline void avoid_update(volatile struct avoid_memory *m,unsigned int state,
    unsigned int action,unsigned int next,int thermal,int proximity,unsigned int near,
    unsigned int use_proximity){
    avoid_update_rate(m,state,action,next,thermal,proximity,near,use_proximity,4);
}
static inline struct choice avoid_choose_rate(const volatile struct avoid_memory *m,
    unsigned int state,unsigned int rng,unsigned int adaptive,unsigned int mask_rate){
    struct choice c;
    c.proposed=16;c.selected=rng&15u;c.kind=0;c.score=-32768;
    unsigned int mask=m->visited[state];
    for(unsigned int i=0;i<TD_ACTIONS;i++){
        unsigned int a=(i+((rng>>8)&15u))&15u;
        if(!(mask&(1u<<a)))continue;
        int q=m->q[state][a];
        if(c.proposed==16||q>c.score){c.proposed=a;c.score=q;}
    }
    if(adaptive){
        if(c.proposed==16)c.kind=3;
        else if(((rng>>16)&mask_rate)==0)c.kind=1;
        else{c.kind=2;c.selected=c.proposed;}
    }
    return c;
}
static inline struct choice avoid_choose(const volatile struct avoid_memory *m,
    unsigned int state,unsigned int rng,unsigned int adaptive){
    return avoid_choose_rate(m,state,rng,adaptive,3u);
}
#endif
