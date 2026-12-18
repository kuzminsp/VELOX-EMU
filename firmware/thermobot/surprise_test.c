/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "surprise.h"
int main(void){
    struct surprise_memory s;struct avoid_memory m;
    assert(sizeof(s)==92);
    surprise_reset(&s);avoid_reset(&m);
    for(unsigned int i=0;i<8;i++)assert(!surprise_observe(&s,2,1));
    assert(s.mean[2]==16&&s.count[2]==8&&s.scored==4);
    assert(surprise_observe(&s,2,20)&&s.boost==24&&s.skipped==1);
    assert(s.mean[2]==16&&s.count[2]==8);
    assert(surprise_observe(&s,3,-24)&&s.count[3]==0);
    m.visited[1]=1;m.q[1][0]=120;m.visited[2]=1;m.q[2][0]=-120;m.visited[3]=1;m.q[3][0]=99;
    surprise_soften(&s,&m,1,2);
    assert(m.q[1][0]==60&&m.q[2][0]==-60&&m.q[3][0]==99&&s.softened==2);
    surprise_soften(&s,&m,1,1);assert(m.q[1][0]==30&&s.softened==3);
    assert(!surprise_observe(&s,4,-2)&&s.mean[4]==-32);
    return 0;
}
