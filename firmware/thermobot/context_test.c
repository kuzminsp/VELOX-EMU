/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "context.h"
int main(void){
    struct context_memory m;struct sensor_memory g;struct choice c;
    context_reset(&m);memory_reset(&g);
    assert(sizeof(m)==416);
    assert(context_index(-1,0)==0&&context_index(0,128)==3&&context_index(1,128)==5);
    assert(mean_q4(1,2)==8&&mean_q4(-1,2)==-8);
    assert(mean_q4(260865,255)==16368);
    for(unsigned int n=1;n<=255;n++)
        for(int x=-1023;x<=1023;x+=17)assert(mean_q4(x,n)==x*16/(int)n);
    // Action 9 is globally best for cold; action 6 is better in context 5.
    for(unsigned int i=0;i<2;i++){
        memory_observe(&g,5,10,8,0,0);
        memory_observe(&g,10,5,-8,0,0);
        context_observe(&m,5,9,-5);
        context_observe(&m,5,6,10);
    }
    c=context_choose(&g,&m,5,400,0x00010003u,1);
    assert(c.kind==2&&c.selected==9);
    c=context_choose(&g,&m,5,400,0x00010003u,2);
    assert(c.kind==2&&c.selected==6);
    c=context_choose(&g,&m,0,400,0x00010003u,2);
    assert(c.kind==2&&c.selected==9);
    c=context_choose(&g,&m,5,400,0x00010003u,0);
    assert(c.kind==0&&c.selected==3);
    int a,b;
    assert(context_forecasts(&g,&m,5,6,&a,&b));
    assert(a==-128&&b==160);
    context_score(&m,1,a,b,9);
    assert(m.scored==1&&m.error_context_q4==16&&m.error_global_q4==272);
    for(unsigned int i=0;i<1000;i++)context_observe(&m,0,0,1023);
    assert(m.bins[0][0].count<=31&&m.bins[0][0].sum>0);
    return 0;
}
