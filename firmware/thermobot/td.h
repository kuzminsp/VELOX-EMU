/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_TD_H
#define THERMOBOT_TD_H
#include "policy.h"
#define TD_STATES 9u
#define TD_ACTIONS 16u
#define TD_LIMIT 8192
/* State = cold/comfortable/hot x previous temperature trend.
 * Q values and reward use Q4 units (1/16 ADC count equivalent). */
struct td_memory {
    unsigned int updates,occupied,bootstrap_nonzero;
    int total_reward,last_reward,last_bootstrap;
    unsigned int last_state,last_action;
    short q[TD_STATES][TD_ACTIONS];
    unsigned char visits[TD_STATES][TD_ACTIONS];
};
static inline unsigned int td_state(unsigned int temperature,int delta){
    unsigned int zone=temperature<471u?0u:temperature>511u?2u:1u;
    unsigned int trend=delta<0?0u:delta>0?2u:1u;
    return zone+ (zone<<1)+trend;
}
static inline void td_reset(volatile struct td_memory *m){
    m->updates=0;m->occupied=0;m->bootstrap_nonzero=0;
    m->total_reward=0;m->last_reward=0;m->last_bootstrap=0;
    m->last_state=0;m->last_action=0;
    for(unsigned int s=0;s<TD_STATES;s++)
        for(unsigned int a=0;a<TD_ACTIONS;a++){m->q[s][a]=0;m->visits[s][a]=0;}
}
static inline int td_reward(unsigned int previous,unsigned int current){
    int d=thermal_deficit((int)current);
    return (thermal_deficit((int)previous)-d)*16+(d==0?8:0);
}
static inline int td_best(const volatile struct td_memory *m,unsigned int state){
    int best=-TD_LIMIT;unsigned int seen=0;
    for(unsigned int a=0;a<TD_ACTIONS;a++){
        if(m->visits[state][a]&&(!seen||m->q[state][a]>best)){
            best=m->q[state][a];seen=1;
        }
    }
    return seen?best:0;
}
/* TD(0) Q-learning: Q <- Q + alpha*(r+gamma*maxQ'-Q).
 * alpha=1/4; gamma=7/8 for delayed, 0 for immediate.
 * Do not bootstrap on unsampled actions. Signed division truncates
 * toward zero; a minimum nonzero step avoids fixed-point dead zones. */
static inline void td_update(volatile struct td_memory *m,unsigned int state,
    unsigned int action,unsigned int next,int reward,unsigned int delayed){
    int next_best=td_best(m,next);
    int bootstrap=delayed?(next_best*7)/8:0;
    int old=m->q[state][action],error=reward+bootstrap-old;
    int step=error/4;if(!step&&error)step=error>0?1:-1;
    int q=old+step;if(q>TD_LIMIT)q=TD_LIMIT;if(q<-TD_LIMIT)q=-TD_LIMIT;
    if(m->visits[state][action]==0)m->occupied++;
    if(m->visits[state][action]<255)m->visits[state][action]++;
    m->q[state][action]=(short)q;
    m->last_reward=reward;m->last_bootstrap=bootstrap;
    if(bootstrap)m->bootstrap_nonzero++;
    m->total_reward+=reward;m->updates++;
}
/* Same 16 actuator pairs and epsilon=1/4 as 0.8.x. Unknown state:
 * random exploration. Otherwise greedy among previously sampled actions. */
static inline struct choice td_choose(const volatile struct td_memory *m,
    unsigned int state,unsigned int rng,unsigned int adaptive){
    struct choice c;
    c.proposed=16;c.selected=rng&15u;c.kind=0;c.score=-32768;
    for(unsigned int i=0;i<TD_ACTIONS;i++){
        unsigned int a=(i+((rng>>8)&15u))&15u;
        if(!m->visits[state][a])continue;
        int q=m->q[state][a];
        if(c.proposed==16||q>c.score){c.proposed=a;c.score=q;}
    }
    if(adaptive){
        if(c.proposed==16)c.kind=3;
        else if(((rng>>16)&3u)==0)c.kind=1;
        else{c.kind=2;c.selected=c.proposed;}
    }
    return c;
}
#endif
