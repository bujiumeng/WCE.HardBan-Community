using System;
using M=WceHardBan.PanelModel;
class PanelCases
{
    static int n;
    static void Check(bool ok,string what){if(!ok)throw new Exception(what);n++;}
    public static void Main()
    {
        foreach(var (w,h) in new[]{(640,480),(800,600),(1024,768),(1280,720),(1366,768),(1920,1080),(2560,1080),(3840,2160),(1000,1200)})
        {
            float f=M.Fit(w,h);
            Check(f>0&&M.Width*f<=w-23&&M.Height*f<=h-23,"画布 "+w+" × "+h);
        }
        Check(M.Pages(0)==1&&M.Page(-1,1)==0,"空列表");
        Check(M.Pages(6)==1&&M.Pages(7)==2&&M.Pages(600)==100,"分页");
        Check(M.Page(99,6)==0&&M.Page(4,25)==4,"删除回退");
        Check(M.Match("甲","","甲乙")&&M.Match("abc","ABC")&&M.Match("6","",null,"", "16"),"搜索");
        Check(!M.Match("无","甲",null,"","乙"),"无匹配");
        Check(M.Line("A\nB\u202eC\u200b")=="A BC","控制字符");
        Check(M.Line("好😊哦",2)=="好😊…","完整字符");
        Check(M.TryNumber(" 2.5 ",out var speed)&&speed==2.5f,"小数");
        Check(M.TryNumber("2，6",out speed)&&speed==2.6f&&M.TryNumber("3,1",out speed),"小数符号");
        Check(!M.TryNumber("NaN",out speed)&&!M.TryNumber("-1",out speed)&&!M.TryNumber("1e999",out speed)&&!M.TryNumber("",out speed),"非法输入");
        int done=0;
        bool valid=true;
        M.Confirmation Plan()=>new("","", "",1,()=>valid,()=>done++,true);
        var p=Plan();
        Check(!p.Confirm(1.1f)&&done==0,"禁止连续误触");
        Check(p.Confirm(2)&&!p.Confirm(2.5f)&&done==1,"只能执行一次");
        valid=false;p=Plan();Check(!p.Confirm(3)&&done==1,"目标失效");
        valid=true;Check(!p.Confirm(4)&&done==1,"过期任务不可复用");
        Check(!Plan().Confirm(21)&&!Plan().Confirm(.5f)&&done==1,"过期和时钟倒退");
        Console.WriteLine("panel PASS "+n);
    }
}
