// SPDX-License-Identifier: MIT OR Apache-2.0
using System;
using System.Collections.Generic;
using System.Drawing;

namespace VeloxEmu
{
    sealed class GpioMeasurement
    {
        public ulong High,Low,Z,X,Edges;
        public ulong? Period,Pulse;
        public static GpioMeasurement Read(Dictionary<string,object> d)
        {
            return new GpioMeasurement{High=LiveSession.U64(d,"high_ticks"),Low=LiveSession.U64(d,"low_ticks"),Z=LiveSession.U64(d,"z_ticks"),X=LiveSession.U64(d,"x_ticks"),Edges=LiveSession.U64(d,"edges"),Period=d["period_ticks"]==null?(ulong?)null:Convert.ToUInt64(d["period_ticks"]),Pulse=d["pulse_ticks"]==null?(ulong?)null:Convert.ToUInt64(d["pulse_ticks"])};
        }
    }
    sealed class RobotWorld
    {
        public const double Side=1000, Radius=40, Track=80, MaxSpeed=200;
        public double X {get;private set;}
        public double Y {get;private set;}
        public double Heading {get;private set;}
        public double Left {get;private set;}
        public double Right {get;private set;}
        public double Seconds {get;private set;}
        public bool Contact {get;private set;}
        public double TravelMm {get;private set;}
        public double ComfortSeconds {get;private set;}
        public double ContactSeconds {get;private set;}
        public readonly List<RectangleF> Obstacles=new List<RectangleF>();
        public readonly List<PointF> Trail=new List<PointF>();
        public void Configure(bool obstacles){Obstacles.Clear();if(obstacles){Obstacles.Add(new RectangleF(450,350,100,300));Obstacles.Add(new RectangleF(700,100,100,160));}Reset();}
        bool Blocked(double x,double y){foreach(var r in Obstacles){double dx=x-Math.Max(r.Left,Math.Min(r.Right,x)),dy=y-Math.Max(r.Top,Math.Min(r.Bottom,y));if(dx*dx+dy*dy<Radius*Radius)return true;}return false;}
        static double RayBox(double x,double y,double dx,double dy,RectangleF r){double lo=0,hi=double.PositiveInfinity; if(!Slab(x,dx,r.Left,r.Right,ref lo,ref hi)||!Slab(y,dy,r.Top,r.Bottom,ref lo,ref hi))return double.PositiveInfinity;return lo;}
        static bool Slab(double p,double v,double a,double b,ref double lo,ref double hi){if(Math.Abs(v)<1e-9)return p>=a&&p<=b;double u=(a-p)/v,w=(b-p)/v;lo=Math.Max(lo,Math.Min(u,w));hi=Math.Min(hi,Math.Max(u,w));return hi>=lo;}
        public RobotWorld(){Reset();}
        public void Reset(){X=200;Y=500;Heading=0;Left=Right=Seconds=TravelMm=ComfortSeconds=ContactSeconds=0;Contact=false;Trail.Clear();Trail.Add(new PointF((float)X,(float)Y));}
        public static double TemperatureAt(double x,double y)
        {return 16+14*x/Side+2*Math.Sin(2*Math.PI*y/Side);}
        public double Temperature {get{return TemperatureAt(X,Y);}}
        public double Distance
        {
            get{
                double dx=Math.Cos(Heading),dy=Math.Sin(Heading);
                double a=dx>1e-9?(Side-X)/dx:dx< -1e-9?-X/dx:double.PositiveInfinity;
                double b=dy>1e-9?(Side-Y)/dy:dy< -1e-9?-Y/dy:double.PositiveInfinity;
                double nearest=Math.Min(a,b);foreach(var r in Obstacles)nearest=Math.Min(nearest,RayBox(X,Y,dx,dy,r));return Math.Max(0,Math.Min(1000,nearest-Radius));
            }
        }
        public int TemperatureCode {get{return (int)Math.Round(Temperature*1023/50);}}
        public int DistanceCode {get{return (int)Math.Round(Distance*1023/1000);}}
        internal static bool Duty(GpioMeasurement old,GpioMeasurement now,out double duty)
        {
            duty=0;
            if(old==null||now==null||now.High<old.High||now.Low<old.Low||now.Z<old.Z||now.X<old.X)return false;
            ulong high=now.High-old.High;
            ulong total=high+(now.Low-old.Low)+(now.Z-old.Z)+(now.X-old.X);
            if(total==0)return false;
            duty=(double)high/total;return true;
        }
        public void Advance(double seconds,double left,double right)
        {
            if(seconds<=0||double.IsNaN(seconds)||double.IsInfinity(seconds))return;
            Left=Math.Max(0,Math.Min(1,left));Right=Math.Max(0,Math.Min(1,right));
            double v=MaxSpeed*(Left+Right)/2, w=MaxSpeed*(Right-Left)/Track;
            Contact=false;
            int steps=(int)Math.Max(1,Math.Ceiling(seconds/0.02));
            double dt=seconds/steps;
            for(int i=0;i<steps;i++){
                double turn=w*dt, next=Heading+turn;
                double dx=Math.Abs(w)<1e-9?v*dt*Math.Cos(Heading):v/w*(Math.Sin(next)-Math.Sin(Heading));
                double dy=Math.Abs(w)<1e-9?v*dt*Math.Sin(Heading):v/w*(Math.Cos(Heading)-Math.Cos(next));
                double nx=X+dx,ny=Y+dy;
                bool hit=nx<Radius||nx>Side-Radius||ny<Radius||ny>Side-Radius;
                nx=Math.Max(Radius,Math.Min(Side-Radius,nx));ny=Math.Max(Radius,Math.Min(Side-Radius,ny));
                if(Blocked(nx,ny))hit=true;else{TravelMm+=Math.Sqrt((nx-X)*(nx-X)+(ny-Y)*(ny-Y));X=nx;Y=ny;}
                if(hit){Contact=true;ContactSeconds+=dt;}if(Temperature>=23&&Temperature<=25)ComfortSeconds+=dt;
                Heading=Math.Atan2(Math.Sin(next),Math.Cos(next));
            }
            Seconds+=seconds;
            var point=new PointF((float)X,(float)Y);var last=Trail[Trail.Count-1];if(Math.Abs(point.X-last.X)+Math.Abs(point.Y-last.Y)>=2){if(Trail.Count>=4096)Trail.RemoveAt(0);Trail.Add(point);}
        }
    }
}
