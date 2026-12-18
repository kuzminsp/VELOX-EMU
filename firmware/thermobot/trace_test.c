/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "trace.h"
int main(void){
    struct trace_memory t;struct avoid_memory m;
    assert(sizeof(t)==36);trace_reset(&t);avoid_reset(&m);
    trace_update(&t,&m,0,1,1,0,0,0,0);
    trace_update(&t,&m,1,2,2,0,0,0,0);
    trace_update(&t,&m,2,3,3,64,0,0,0);
    assert(m.q[2][3]==16&&m.q[1][2]==8&&m.q[0][1]==4);
    assert(t.propagated==2&&t.positive==2&&t.used==3&&m.updates==3);
    trace_update(&t,&m,1,2,4,-64,0,0,0);
    assert(t.negative>0&&t.used==3&&t.key[0]==18);
    trace_clear(&t);assert(t.used==0&&t.clears==1);
    short old=m.q[0][1];
    trace_update(&t,&m,5,1,6,64,0,0,0);
    assert(m.q[0][1]==old);
    for(unsigned int i=0;i<12;i++)trace_update(&t,&m,7,i,8,64,0,0,0);
    assert(t.used==6&&t.max_used==6);
    m.q[7][11]=8190;
    trace_update(&t,&m,8,0,9,16000,0,0,1);
    assert(m.q[7][11]==8192);
    assert(t.propagated==t.positive+t.negative);
    return 0;
}
