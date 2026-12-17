/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "prediction.h"
int main(void){
    struct sensor_memory m;
    struct prediction_report r;
    int p[3];
    memory_reset(&m);prediction_reset(&r);
    assert(!predict(&m,4,8,p)&&p[0]==0&&p[1]==0&&p[2]==0);
    prediction_score(&r,0,p,10,-20,30);
    memory_observe(&m,4,8,10,-20,30);
    assert(predict(&m,4,8,p)&&p[0]==10&&p[1]==-20&&p[2]==30);
    prediction_score(&r,1,p,12,-18,20);
    memory_observe(&m,4,8,12,-18,20);
    assert(predict(&m,4,8,p)&&p[0]==11&&p[1]==-19&&p[2]==25);
    const struct prediction_stats *s=&r.slot[r.active];
    assert(s->scored==1&&s->cold==1);
    assert(s->error[0]==2&&s->error[1]==2&&s->error[2]==10);
    assert(s->baseline[0]==12&&s->baseline[1]==18&&s->baseline[2]==20);
    for(unsigned int n=1;n<=255;n++){
        for(int x=-1023;x<=1023;x+=17){
            assert(signed_mean(x*(int)n,n)==x);
            assert(signed_mean(x,n)==x/(int)n);
        }
    }
    assert(signed_mean(260865,255)==1023);
    assert(signed_mean(-260865,255)==-1023);
    return 0;
}
