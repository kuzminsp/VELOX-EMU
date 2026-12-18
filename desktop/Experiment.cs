// SPDX-License-Identifier: MIT OR Apache-2.0
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace VeloxEmu
{
    sealed class ExperimentConfig
    {
        public string Firmware {get;set;}
        public string Output {get;set;}
        public int Instructions {get;set;}
        public int TicksPerSecond {get;set;}
        public bool Obstacles {get;set;}
        public int Repeat {get;set;}
        public int Seed {get;set;}
        public bool VarySeed {get;set;}
        public bool? Trace {get;set;}
        public WorldConfig World {get;set;}
        public bool ObserveThermobot {get;set;}
        public bool ExperienceCheckpoint {get;set;}
        public string ExperienceInput {get;set;}
        public ThermalPhase[] ThermalPhases {get;set;}
    }
    static class Experiment
    {
        static GpioMeasurement Read(LiveSession live,string pin)
        {
            var all=(Dictionary<string,object>)live.State["gpio_stats"];
            return GpioMeasurement.Read((Dictionary<string,object>)all[pin]);
        }
        static void Sensors(LiveSession live,RobotWorld world)
        {
            live.Send(LiveSession.Request("adc","channel",0,"value",world.TemperatureCode));
            live.Send(LiveSession.Request("adc","channel",1,"value",world.DistanceCode));
        }
        const int ExperienceAddress=0x3c00,ExperiencePayload=612,ExperienceLength=628;
        static uint ExperienceCrc(byte[] bytes,int offset,int count)
        {
            uint crc=0xffffffffu;
            for(int i=0;i<count;i++){
                crc^=bytes[offset+i];
                for(int b=0;b<8;b++)crc=(crc>>1)^((crc&1u)!=0?0xedb88320u:0u);
            }
            return ~crc;
        }
        static byte[] ExperienceBlob(byte[] payload,int offset)
        {
            byte[] blob=new byte[ExperienceLength];
            Buffer.BlockCopy(BitConverter.GetBytes(0x56455831u),0,blob,0,4);
            Buffer.BlockCopy(BitConverter.GetBytes(1u),0,blob,4,4);
            Buffer.BlockCopy(BitConverter.GetBytes((uint)ExperiencePayload),0,blob,8,4);
            Buffer.BlockCopy(payload,offset,blob,16,ExperiencePayload);
            Buffer.BlockCopy(BitConverter.GetBytes(ExperienceCrc(blob,16,ExperiencePayload)),0,blob,12,4);
            return blob;
        }
        static uint ValidateExperience(byte[] blob)
        {
            if(blob.Length!=ExperienceLength||BitConverter.ToUInt32(blob,0)!=0x56455831u||
                BitConverter.ToUInt32(blob,4)!=1||BitConverter.ToUInt32(blob,8)!=ExperiencePayload||
                BitConverter.ToUInt32(blob,12)!=ExperienceCrc(blob,16,ExperiencePayload))
                throw new InvalidDataException("Experience checkpoint header or CRC invalid");
            uint occupied=0;
            for(int j=0;j<288;j++){
                int q=BitConverter.ToInt16(blob,16+j*2);
                uint mask=BitConverter.ToUInt16(blob,592+(j/16)*2);
                bool visited=(mask&(1u<<(j%16)))!=0;
                if(q<-8192||q>8192||(!visited&&q!=0))throw new InvalidDataException("Experience checkpoint values invalid");
                if(visited)occupied++;
            }
            return occupied;
        }
        static void ValidatePhases(ExperimentConfig c)
        {
            if(c.ThermalPhases==null)return;
            if(c.ThermalPhases.Length<1||c.ThermalPhases.Length>64)throw new ArgumentException("Invalid phase count");
            if(c.World!=null&&c.World.RandomField)throw new ArgumentException("ThermalPhases and RandomField conflict");
            long total=0;var names=new HashSet<string>();
            foreach(var p in c.ThermalPhases){
                if(p==null||string.IsNullOrWhiteSpace(p.Name)||p.Name.Length>64||!names.Add(p.Name)||p.Instructions<1)
                    throw new ArgumentException("Invalid thermal phase");
                RobotWorld.ValidateField(p.TemperatureBase,p.GradientX,p.GradientY,p.Wave);
                total+=p.Instructions;
            }
            if(total!=c.Instructions)throw new ArgumentException("Phase instruction budgets must sum to Instructions");
        }
        sealed class PhaseMeasurement
        {
            public double StartSeconds,StartTravel,StartComfort,StartDiscomfort,StartContact;
            public double? FirstComfort;
            public object StartPose;
            public ulong StartInstruction,StartTicks;
            public PhaseMeasurement(RobotWorld w,ulong instruction,ulong ticks)
            {
                StartSeconds=w.Seconds;StartTravel=w.TravelMm;StartComfort=w.ComfortSeconds;
                StartDiscomfort=w.DiscomfortDegreeSeconds;StartContact=w.ContactSeconds;
                StartPose=Pose(w);StartInstruction=instruction;StartTicks=ticks;
                Observe(w);
            }
            public void Observe(RobotWorld w)
            {
                if(!FirstComfort.HasValue&&w.Temperature>=23&&w.Temperature<=25)FirstComfort=w.Seconds-StartSeconds;
            }
            static object Pose(RobotWorld w){return new {x_mm=w.X,y_mm=w.Y,heading_rad=w.Heading,temp_c=w.Temperature,distance_mm=w.Distance};}
            public object Finish(RobotWorld w,LiveSession live,ThermalPhase phase,bool observe)
            {
                double seconds=w.Seconds-StartSeconds;
                object guest=null;
                if(observe){
                    byte[] header=live.Memory(0x20000000UL,40);
                    uint version=BitConverter.ToUInt32(header,4);
                    if(BitConverter.ToUInt32(header,0)!=0x54424f54u||version<7||version>8)
                        throw new InvalidDataException("Phased guest requires ThermoBot observer 7 or 8");
                    byte[] pol=live.Memory(0x20000028UL,68);
                    uint active=BitConverter.ToUInt32(pol,0);
                    if(active>1)throw new InvalidDataException("Invalid phased policy slot");
                    int off=4+(int)active*32;
                    byte[] mem=live.Memory(0x2000006cUL,656);
                    byte[] blob=ExperienceBlob(mem,44);
                    uint occupied=0;
                    for(int j=0;j<18;j++){uint mask=BitConverter.ToUInt16(mem,620+j*2);for(int b=0;b<16;b++)if((mask&(1u<<b))!=0)occupied++;}
                    object rates=null, surprise=null, trace=null, body=null, trust=null, plan=null;
                    if(BitConverter.ToUInt32(header,8)>=23){
                        byte[] z=live.Memory(0x200003f8UL,8);
                        plan=new {considered=BitConverter.ToUInt32(z,0),changed=BitConverter.ToUInt32(z,4)};
                    }
                    if(BitConverter.ToUInt32(header,8)>=20){
                        byte[] z=live.Memory(0x200003d8UL,32);
                        trust=new {temp_used=BitConverter.ToUInt32(z,16),range_used=BitConverter.ToUInt32(z,20),changes=BitConverter.ToUInt32(z,24),scored=BitConverter.ToUInt32(z,28),confidence=Enumerable.Range(0,16).Select(a=>new {action=a,temp=(z[a]&15)-7,range=(z[a]>>4)-7}).ToArray()};
                    }
                    if(BitConverter.ToUInt32(header,8)>=18){
                        byte[] z=live.Memory(0x20000374UL,100);
                        body=new {scored=BitConverter.ToUInt32(z,0),error_temp=BitConverter.ToUInt32(z,4),error_range=BitConverter.ToUInt32(z,8),baseline_temp=BitConverter.ToUInt32(z,12),baseline_range=BitConverter.ToUInt32(z,16),candidates=BitConverter.ToUInt32(z,20),used=BitConverter.ToUInt32(z,24),changed=BitConverter.ToUInt32(z,28),rejected=BitConverter.ToUInt32(z,32)};
                    }
                    if(BitConverter.ToUInt32(header,8)==17){
                        byte[] z=live.Memory(0x20000374UL,36);
                        trace=new {propagated=BitConverter.ToUInt32(z,0),positive=BitConverter.ToUInt32(z,4),negative=BitConverter.ToUInt32(z,8),clears=BitConverter.ToUInt32(z,12),used=BitConverter.ToUInt32(z,16),max_used=BitConverter.ToUInt32(z,20)};
                    }
                    if(BitConverter.ToUInt32(header,8)>=16){
                        byte[] z=live.Memory(0x20000318UL,92);
                        surprise=new {scored=BitConverter.ToUInt32(z,0),shocks=BitConverter.ToUInt32(z,4),softened=BitConverter.ToUInt32(z,8),fast_updates=BitConverter.ToUInt32(z,12),boost=BitConverter.ToUInt32(z,16),skipped=BitConverter.ToUInt32(z,20),peak_error=BitConverter.ToUInt32(z,24)};
                    }
                    if(version==8){
                        byte[] ex=live.Memory(0x200002fcUL,28);
                        rates=new {low=BitConverter.ToUInt32(ex,16),normal=BitConverter.ToUInt32(ex,20),high=BitConverter.ToUInt32(ex,24)};
                    }
                    guest=new {version=version,mode=BitConverter.ToUInt32(header,8),epochs=BitConverter.ToUInt32(header,12),
                        updates=BitConverter.ToUInt32(mem,0),occupied=occupied,q_crc=BitConverter.ToUInt32(blob,12),
                        steps=BitConverter.ToUInt32(pol,off),random=BitConverter.ToUInt32(pol,off+4),explore=BitConverter.ToUInt32(pol,off+8),exploit=BitConverter.ToUInt32(pol,off+12),rates=rates,surprise=surprise,trace=trace,body=body,trust=trust,plan=plan};
                }
                return new {name=phase.Name,field=phase,start_instruction=StartInstruction,end_instruction=LiveSession.U64(live.State,"instructions"),
                    start_ticks=StartTicks,end_ticks=LiveSession.U64(live.State,"ticks"),start_seconds=StartSeconds,seconds=seconds,end_seconds=w.Seconds,
                    start_pose=StartPose,end_pose=Pose(w),first_comfort_seconds=FirstComfort,
                    comfort_seconds=w.ComfortSeconds-StartComfort,contact_seconds=w.ContactSeconds-StartContact,
                    discomfort_degree_seconds=w.DiscomfortDegreeSeconds-StartDiscomfort,travel_mm=w.TravelMm-StartTravel,guest=guest};
            }
        }
        public static int Execute(string configPath)
        {
            var json=new JavaScriptSerializer();
            configPath=Path.GetFullPath(configPath);
            if(new FileInfo(configPath).Length>65536)throw new ArgumentException("Configuration too large");
            var c=json.Deserialize<ExperimentConfig>(File.ReadAllText(configPath));
            if(c==null||string.IsNullOrWhiteSpace(c.Firmware)||string.IsNullOrWhiteSpace(c.Output)||c.Instructions<1||c.Instructions>10000000||c.TicksPerSecond<1000||c.TicksPerSecond>48000000||c.Repeat<1||c.Repeat>100)throw new ArgumentException("Invalid experiment configuration");
            ValidatePhases(c);
            string baseDir=Path.GetDirectoryName(configPath);
            string firmware=Path.GetFullPath(Path.Combine(baseDir,c.Firmware)),root=Path.GetFullPath(Path.Combine(baseDir,c.Output));
            if(!File.Exists(firmware))throw new FileNotFoundException("Firmware",firmware);
            Directory.CreateDirectory(root);
            byte[] bootExperience=null;uint expectedRestore=0;
            if(c.ExperienceCheckpoint){
                if(!c.ObserveThermobot)throw new ArgumentException("Experience requires ThermoBot observation");
                bootExperience=string.IsNullOrWhiteSpace(c.ExperienceInput)?ExperienceBlob(new byte[ExperiencePayload],0):File.ReadAllBytes(Path.GetFullPath(Path.Combine(baseDir,c.ExperienceInput)));
                expectedRestore=ValidateExperience(bootExperience);
                if(new FileInfo(firmware).Length>ExperienceAddress)throw new InvalidDataException("Firmware overlaps experience flash page");
                byte[] program=File.ReadAllBytes(firmware),image=new byte[ExperienceAddress+ExperienceLength];
                for(int j=0;j<image.Length;j++)image[j]=0xff;
                Buffer.BlockCopy(program,0,image,0,program.Length);
                Buffer.BlockCopy(bootExperience,0,image,ExperienceAddress,ExperienceLength);
                firmware=Path.Combine(root,"experience-boot.bin");File.WriteAllBytes(firmware,image);
                File.WriteAllBytes(Path.Combine(root,"experience-input.bin"),bootExperience);
            }else if(!string.IsNullOrWhiteSpace(c.ExperienceInput))throw new ArgumentException("ExperienceInput requires ExperienceCheckpoint:true");
            var summaries=new List<object>();
            for(int i=0;i<c.Repeat;i++)
            {
                int seed=unchecked(c.Seed+(c.VarySeed?i:0));
                var world=new RobotWorld();world.Configure(c.Obstacles,c.World,seed);
                var phases=c.ThermalPhases;
                if(phases!=null)world.SetField(phases[0]);
                var phaseResults=new List<object>();
                var initial=new {seed=seed,width=world.Width,height=world.Height,x_mm=world.X,y_mm=world.Y,heading_rad=world.Heading,temp_c=world.Temperature,distance_mm=world.Distance,temperature_base=world.BaseTemperature,gradient_x=world.GradientX,gradient_y=world.GradientY,wave=world.Wave,rectangles=world.Obstacles.ConvertAll(rect=>new double[]{rect.X,rect.Y,rect.Width,rect.Height})};
                using(var live=new LiveSession(firmware,root,c.Trace??true))
                {
                    File.WriteAllText(Path.Combine(live.DirectoryPath,"world.json"),json.Serialize(initial),Encoding.UTF8);
                    if(phases!=null)File.WriteAllText(Path.Combine(live.DirectoryPath,"phases.json"),json.Serialize(phases),Encoding.UTF8);
                    Sensors(live,world);
                    var left=Read(live,"PC1");var right=Read(live,"PC4");
                    ulong ticks=LiveSession.U64(live.State,"ticks"),remaining=(ulong)c.Instructions;
                    int phaseIndex=0;
                    ulong phaseEnd=phases==null?remaining:(ulong)phases[0].Instructions;
                    PhaseMeasurement measurement=phases==null?null:new PhaseMeasurement(world,0,ticks);
                    using(var csv=new StreamWriter(Path.Combine(live.DirectoryPath,"robot.csv"),false,Encoding.UTF8))
                    {
                        csv.WriteLine("ticks,seconds,x_mm,y_mm,heading_rad,left_duty,right_duty,temp_c,distance_mm,contact"+(phases==null?"":",phase_index"));
                        while(remaining>0&&!live.Terminal)
                        {
                            ulong before=LiveSession.U64(live.State,"instructions");
                            ulong budget=Math.Min(remaining,1000UL);
                            if(phases!=null)budget=Math.Min(budget,phaseEnd-before);
                            live.Send(LiveSession.Request("run","count",budget));
                            ulong executed=LiveSession.U64(live.State,"instructions")-before;
                            remaining-=Math.Min(remaining,executed);
                            ulong now=LiveSession.U64(live.State,"ticks");
                            var l=Read(live,"PC1");var r=Read(live,"PC4");double dl,dr;
                            if(now>ticks&&RobotWorld.Duty(left,l,out dl)&&RobotWorld.Duty(right,r,out dr))
                            {
                                world.Advance((double)(now-ticks)/c.TicksPerSecond,dl,dr);
                                csv.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8:R},{9}",now,world.Seconds,world.X,world.Y,world.Heading,world.Left,world.Right,world.Temperature,world.Distance,world.Contact?1:0)+(phases==null?"":","+phaseIndex.ToString(CultureInfo.InvariantCulture)));
                                if(measurement!=null)measurement.Observe(world);
                            }
                            left=l;right=r;ticks=now;
                            if(phases!=null&&before+executed==phaseEnd){
                                phaseResults.Add(measurement.Finish(world,live,phases[phaseIndex],c.ObserveThermobot));
                                phaseIndex++;
                                if(phaseIndex<phases.Length){
                                    world.SetField(phases[phaseIndex]);
                                    phaseEnd+=(ulong)phases[phaseIndex].Instructions;
                                    measurement=new PhaseMeasurement(world,before+executed,now);
                                }
                            }
                            if(live.Reason!="InstructionLimit"||executed==0)break;
                            if(!live.Terminal)Sensors(live,world);
                        }
                    }
                    if(phases!=null&&(phaseResults.Count!=phases.Length||remaining!=0))
                        throw new InvalidOperationException("Thermal phase experiment ended prematurely");
                    object observation=null, associations=null, prediction=null, policy=null, context=null, td=null, avoidance=null, experience=null;
                    if(c.ObserveThermobot){
                        byte[] bytes=live.Memory(0x20000000UL,40);
                        var fields=new[]{"magic","version","mode","epochs","input0","input1","comfort","output0","output1","rng"};
                        var values=new Dictionary<string,uint>();
                        for(int j=0;j<fields.Length;j++)values[fields[j]]=BitConverter.ToUInt32(bytes,j*4);
                        if(values["magic"]!=0x54424f54u||(values["version"]<1||values["version"]>8))throw new InvalidDataException("ThermoBot observer signature mismatch");
                        observation=values;
                        if(values["version"]>=2&&values["version"]<=6){
                            byte[] mem=live.Memory(0x20000028UL,268);
                            var bins=new List<object>();
                            for(int j=0;j<16;j++){
                                int offset=12+j*16;
                                bins.Add(new {index=j,output0_bin=j&3,output1_bin=j>>2,count=BitConverter.ToUInt32(mem,offset),sum0=BitConverter.ToInt32(mem,offset+4),sum1=BitConverter.ToInt32(mem,offset+8),sum_comfort=BitConverter.ToInt32(mem,offset+12)});
                            }
                            associations=new {samples=BitConverter.ToUInt32(mem,0),nonzero=BitConverter.ToUInt32(mem,4),occupied=BitConverter.ToUInt32(mem,8),bins=bins};
                        }
                        if(values["version"]>=3&&values["version"]<=6){
                            byte[] p=live.Memory(0x20000134UL,92);
                            uint active=BitConverter.ToUInt32(p,0);
                            if(active>1)throw new InvalidDataException("ThermoBot prediction slot invalid");
                            int offset=4+(int)active*44;
                            uint scored=BitConverter.ToUInt32(p,offset);
                            var errors=new uint[3];var baseline=new uint[3];var last=new int[3];
                            for(int j=0;j<3;j++){
                                errors[j]=BitConverter.ToUInt32(p,offset+8+j*4);
                                baseline[j]=BitConverter.ToUInt32(p,offset+20+j*4);
                                last[j]=BitConverter.ToInt32(p,offset+32+j*4);
                            }
                            prediction=new {scored=scored,cold=BitConverter.ToUInt32(p,offset+4),absolute_error=errors,zero_baseline_error=baseline,last_prediction=last,channels=new[]{"temperature_adc","range_adc","comfort"}};
                        }
                        if(values["version"]>=4){
                            byte[] p=live.Memory(values["version"]>=7?0x20000028UL:0x20000190UL,68);
                            uint active=BitConverter.ToUInt32(p,0);
                            if(active>1)throw new InvalidDataException("ThermoBot policy slot invalid");
                            int offset=4+(int)active*32;
                            policy=new {steps=BitConverter.ToUInt32(p,offset),random=BitConverter.ToUInt32(p,offset+4),explore=BitConverter.ToUInt32(p,offset+8),exploit=BitConverter.ToUInt32(p,offset+12),fallback=BitConverter.ToUInt32(p,offset+16),proposed=BitConverter.ToUInt32(p,offset+20),selected=BitConverter.ToUInt32(p,offset+24),score=BitConverter.ToInt32(p,offset+28)};
                        }
                        if(values["version"]==5){
                            byte[] p=live.Memory(0x200001d4UL,416);
                            var bins=new List<object>();
                            for(int j=0;j<96;j++){
                                int offset=32+j*4;
                                bins.Add(new {context=j/16,action=j%16,sum=BitConverter.ToInt16(p,offset),count=BitConverter.ToUInt16(p,offset+2)});
                            }
                            context=new {samples=BitConverter.ToUInt32(p,0),occupied=BitConverter.ToUInt32(p,4),scored=BitConverter.ToUInt32(p,8),error_context_q4=BitConverter.ToUInt32(p,12),error_global_q4=BitConverter.ToUInt32(p,16),context_used=BitConverter.ToUInt32(p,20),last_context=BitConverter.ToUInt32(p,24),last_selected=BitConverter.ToUInt32(p,28),bins=bins};
                        }
                        if(values["version"]==6){
                            byte[] p=live.Memory(0x200001d4UL,464);
                            var cells=new List<object>();
                            for(int j=0;j<144;j++)cells.Add(new {state=j/16,action=j%16,q4=BitConverter.ToInt16(p,32+j*2),visits=p[320+j]});
                            td=new {updates=BitConverter.ToUInt32(p,0),occupied=BitConverter.ToUInt32(p,4),bootstrap_nonzero=BitConverter.ToUInt32(p,8),total_reward_q4=BitConverter.ToInt32(p,12),last_reward_q4=BitConverter.ToInt32(p,16),last_bootstrap_q4=BitConverter.ToInt32(p,20),last_state=BitConverter.ToUInt32(p,24),last_action=BitConverter.ToUInt32(p,28),cells=cells};
                        }
                        if(values["version"]>=7){
                            byte[] p=live.Memory(0x2000006cUL,656);
                            var cells=new List<object>();
                            for(int j=0;j<288;j++){
                                uint mask=BitConverter.ToUInt16(p,620+(j/16)*2);
                                cells.Add(new {state=j/16,action=j%16,q4=BitConverter.ToInt16(p,44+j*2),visited=(mask&(1u<<(j%16)))!=0});
                            }
                            if(values["version"]==8){
                                byte[] e=live.Memory(0x200002fcUL,28);
                                uint accepted=BitConverter.ToUInt32(e,0),restored=BitConverter.ToUInt32(e,4),crc=BitConverter.ToUInt32(e,8);
                                if(bootExperience!=null&&(accepted!=1||restored!=expectedRestore||crc!=BitConverter.ToUInt32(bootExperience,12)))throw new InvalidDataException("Guest did not restore supplied experience");
                                byte[] snapshot=ExperienceBlob(p,44);uint snapshotCount=ValidateExperience(snapshot);
                                File.WriteAllBytes(Path.Combine(live.DirectoryPath,"experience.bin"),snapshot);
                                experience=new {accepted=accepted,restored=restored,crc=crc,stall=BitConverter.ToUInt32(e,12),low_rate=BitConverter.ToUInt32(e,16),normal_rate=BitConverter.ToUInt32(e,20),high_rate=BitConverter.ToUInt32(e,24),snapshot_crc=BitConverter.ToUInt32(snapshot,12),snapshot_occupied=snapshotCount};
                            }
                            avoidance=new {updates=BitConverter.ToUInt32(p,0),occupied=BitConverter.ToUInt32(p,4),bootstrap_nonzero=BitConverter.ToUInt32(p,8),near_steps=BitConverter.ToUInt32(p,12),total_reward_q4=BitConverter.ToInt32(p,16),total_thermal_q4=BitConverter.ToInt32(p,20),total_proximity_q4=BitConverter.ToInt32(p,24),last_reward_q4=BitConverter.ToInt32(p,28),last_bootstrap_q4=BitConverter.ToInt32(p,32),last_state=BitConverter.ToUInt32(p,36),last_action=BitConverter.ToUInt32(p,40),cells=cells};
                        }
                        if(bootExperience!=null&&values["version"]!=8)throw new InvalidDataException("Wrong firmware for experience checkpoint");
                    }
                    var summary=new {phases=phaseResults,observation=observation,associations=associations,prediction=prediction,policy=policy,context=context,td=td,avoidance=avoidance,experience=experience,trial=i+1,seed=seed,initial=initial,instructions=LiveSession.U64(live.State,"instructions"),ticks=ticks,seconds=world.Seconds,x_mm=world.X,y_mm=world.Y,heading_rad=world.Heading,travel_mm=world.TravelMm,comfort_seconds=world.ComfortSeconds,discomfort_degree_seconds=world.DiscomfortDegreeSeconds,contact_seconds=world.ContactSeconds,reason=live.Reason,directory=live.DirectoryPath};
                    summaries.Add(summary);
                    File.WriteAllText(Path.Combine(live.DirectoryPath,"summary.json"),json.Serialize(summary),Encoding.UTF8);
                    if(live.Reason.StartsWith("Fault",StringComparison.Ordinal))throw new InvalidOperationException(live.Reason);
                }
            }
            string report=json.Serialize(summaries);
            File.WriteAllText(Path.Combine(root,"summary.json"),report,Encoding.UTF8);
            Console.WriteLine(report);return 0;
        }
    }
    static class ExperimentProgram
    {
        public static int Main(string[] args)
        {
            try{Console.InputEncoding=new UTF8Encoding(false);if(args.Length!=1)throw new ArgumentException("Usage: VELOX-Experiment.exe config.json");return Experiment.Execute(args[0]);}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
