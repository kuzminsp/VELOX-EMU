/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "td.h"
int main(void){
    struct td_memory immediate,delayed;
    td_reset(&immediate);td_reset(&delayed);
    assert(sizeof(immediate)==464);
    assert(td_state(400,-1)==0&&td_state(490,0)==4&&td_state(560,1)==8);
    assert(td_reward(400,410)==160&&td_reward(490,490)==8);
    // A first step has zero reward; the next state contains useful action 2.
    // Backward propagation should value action 1 only in the discounted model.
    for(unsigned int i=0;i<16;i++){
        td_update(&immediate,1,2,2,160,0);
        td_update(&delayed,1,2,2,160,1);
    }
    td_update(&immediate,0,1,1,0,0);
    td_update(&delayed,0,1,1,0,1);
    assert(immediate.q[0][1]==0&&delayed.q[0][1]>0);
    assert(delayed.bootstrap_nonzero==1&&immediate.bootstrap_nonzero==0);
    td_update(&delayed,0,3,2,-64,1);
    struct choice c=td_choose(&delayed,0,0x00010003u,1);
    assert(c.kind==2&&c.selected==1);
    c=td_choose(&delayed,0,0x00000003u,1);
    assert(c.kind==1&&c.selected==3);
    c=td_choose(&delayed,0,0x00010003u,0);
    assert(c.kind==0&&c.selected==3);
    for(unsigned int i=0;i<1000;i++)td_update(&delayed,2,0,2,8192,1);
    assert(delayed.q[2][0]==TD_LIMIT&&delayed.visits[2][0]==255);
    for(unsigned int i=0;i<1000;i++)td_update(&delayed,2,0,2,-8192,1);
    assert(delayed.q[2][0]==-TD_LIMIT);
    return 0;
}
