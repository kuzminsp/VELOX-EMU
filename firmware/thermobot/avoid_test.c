/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "avoid.h"
int main(void){
    struct avoid_memory thermal,balanced;
    avoid_reset(&thermal);avoid_reset(&balanced);
    assert(sizeof(thermal)==656);
    assert(avoid_state(400,-1,154)==0&&avoid_state(560,1,0)==17);
    assert(proximity_reward(500,500)==0);
    assert(proximity_reward(154,0)==-346);
    assert(proximity_reward(0,0)==-38);
    assert(proximity_reward(0,154)==308);
    // Same state/action/reward observations; only one learner uses proximity.
    avoid_update(&thermal,1,2,0,32,-100,1,0);
    avoid_update(&balanced,1,2,0,32,-100,1,1);
    assert(thermal.q[1][2]>0&&balanced.q[1][2]<0);
    avoid_update(&thermal,1,3,0,0,100,0,0);
    avoid_update(&balanced,1,3,0,0,100,0,1);
    assert(avoid_choose(&thermal,1,0x10003u,1).selected==2);
    assert(avoid_choose(&balanced,1,0x10003u,1).selected==3);
    assert(thermal.total_reward==thermal.total_thermal);
    assert(balanced.total_reward==balanced.total_thermal+balanced.total_proximity);
    assert(balanced.occupied==2&&balanced.near_steps==1);
    assert(avoid_choose(&balanced,1,0x10002u,0).selected==2);
    for(unsigned int i=0;i<1000;i++)avoid_update(&balanced,17,15,17,8192,0,1,1);
    assert(balanced.q[17][15]==TD_LIMIT&&(balanced.visited[17]&0x8000));
    return 0;
}
