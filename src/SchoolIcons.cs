using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    // 在统一的 32 单位画布上绘制线图，字体缺少特殊符号时仍能显示。
    internal static class SchoolIcons
    {
        internal const int Home = 0, People = 1, List = 2, Share = 3, Shield = 4, Rule = 5,
            Room = 6, Update = 7, Close = 8, Search = 9, Check = 10, Eye = 11, Arrow = 12,
            Bell = 13, Book = 14, Star = 15, Clock = 16, Sound = 17;
        const int Size = 96;
        const float Zoom = Size / 32f;
        static readonly Dictionary<int, Texture2D> Cache = new Dictionary<int, Texture2D>();

        sealed class Pen
        {
            internal readonly Color32[] Pixels = new Color32[Size*Size];

            internal void Path(params float[] points)
            {
                for (int k = 2; k < points.Length; k += 2)
                    Line(points[k-2],points[k-1],points[k],points[k+1]);
            }

            internal void Line(float ax, float ay, float bx, float by, float width = 2.4f)
            {
                float dx = bx-ax, dy = by-ay, inv = 1f / Mathf.Max(.001f,dx*dx+dy*dy);
                int l = Mathf.Max(0,Mathf.FloorToInt((Mathf.Min(ax,bx)-width)*Zoom));
                int t = Mathf.Max(0,Mathf.FloorToInt((Mathf.Min(ay,by)-width)*Zoom));
                int r = Mathf.Min(Size,Mathf.CeilToInt((Mathf.Max(ax,bx)+width)*Zoom));
                int b = Mathf.Min(Size,Mathf.CeilToInt((Mathf.Max(ay,by)+width)*Zoom));
                for (int y=t;y<b;y++)
                for (int x=l;x<r;x++)
                {
                    float ux=(x+.5f)/Zoom-ax, uy=(y+.5f)/Zoom-ay;
                    float k=Mathf.Clamp01((ux*dx+uy*dy)*inv);
                    ux -= k*dx; uy -= k*dy;
                    float coverage = Mathf.Clamp01(.5f + (width*.5f-Mathf.Sqrt(ux*ux+uy*uy))*Zoom);
                    int i=(Size-y-1)*Size+x;
                    byte a = (byte)(coverage*255f);
                    if(a>Pixels[i].a)Pixels[i]=new Color32(255,255,255,a);
                }
            }

            internal void Circle(float x,float y,float r)
            {
                float px=x+r,py=y;
                for (int i=1;i<=32;i++)
                {
                    float angle=i*Mathf.PI/16f, nx=x+r*Mathf.Cos(angle), ny=y+r*Mathf.Sin(angle);
                    Line(px,py,nx,ny);px=nx;py=ny;
                }
            }
        }

        static Texture2D Make(int index)
        {
            var p=new Pen();
            switch(index)
            {
                case Home:
                    p.Path(4,4,13,4,13,14,4,14,4,4);p.Path(19,4,28,4,28,10,19,10,19,4);
                    p.Path(4,20,13,20,13,28,4,28,4,20);p.Path(19,16,28,16,28,28,19,28,19,16);break;
                case People:
                    p.Circle(12,9.5f,5);p.Path(3,27,3.6f,23,6,20,9,19,15,19,18,20,20.5f,23,21,27);
                    p.Path(21,5,24,7,24.5f,10,23.5f,13,21,14);p.Path(24,19,27,21,29,26);break;
                case List:
                    p.Path(9,5,5,5,5,28,27,28,27,5,23,5);p.Path(11,3,21,3,21,8,11,8,11,3);
                    p.Path(11,15,21,15);p.Path(11,21,19,21);break;
                case Share:
                    p.Circle(7,16,4);p.Circle(24,7,4);p.Circle(24,25,4);
                    p.Path(11,14,20,9);p.Path(11,18,20,23);break;
                case Shield:
                    p.Path(16,2.5f,27,7,27,14,26,19,23,24,20,26.5f,16,29,12,26.5f,9,24,6,19,5,14,5,7,16,2.5f);
                    p.Path(10.5f,15.5f,14.5f,19.5f,22,11.5f);break;
                case Rule:
                    p.Path(4,9,10,9);p.Circle(14,9,3.5f);p.Path(18,9,28,9);
                    p.Path(4,23,16,23);p.Circle(20,23,3.5f);p.Path(24,23,28,23);break;
                case Room:
                    p.Path(3,14,16,3,29,14);p.Path(6,12,6,27,13,27,13,19,19,19,19,27,26,27,26,12);break;
                case Update:
                    p.Path(27,11,23,6,18,4,13,4,8,7,5,11,4,15);p.Path(27,4,27,11,20,11);
                    p.Path(5,21,9,26,14,28,19,28,24,25,27,21,28,17);p.Path(5,28,5,21,12,21);break;
                case Close:p.Path(7,7,25,25);p.Path(25,7,7,25);break;
                case Search:p.Circle(13,13,9);p.Path(20,20,28,28);break;
                case Check:p.Path(5,16,13,24,28,8);break;
                case Eye:
                    p.Path(2,16,6,11,10,8,16,6,22,8,26,11,30,16,26,21,22,24,16,26,10,24,6,21,2,16);
                    p.Circle(16,16,5);break;
                case Arrow:p.Path(11,6,21,16,11,26);break;
                case Bell:
                    p.Path(5,23,8,18,8,12,10,7,13,5,16,4,19,5,22,7,24,12,24,18,27,23,5,23);
                    p.Path(13,27,16,29,19,27);break;
                case Book:
                    p.Path(16,9,12,6,3,5,3,24,11,25,16,28,21,25,29,24,29,5,20,6,16,9,16,28);break;
                case Star:p.Path(16,2,19,12,29,16,19,19,16,30,13,19,3,16,13,12,16,2);break;
                case Clock:p.Circle(16,16,12);p.Path(16,8,16,16,22,19);break;
                case Sound:
                    p.Path(3,12,9,12,16,5,16,27,9,20,3,20,3,12);
                    p.Path(21,11,23,14,23,18,21,21);p.Path(25,6,29,13,29,19,25,26);break;
            }
            var tex=new Texture2D(Size,Size,TextureFormat.RGBA32,true);
            tex.wrapMode=TextureWrapMode.Clamp;
            tex.hideFlags=HideFlags.HideAndDontSave;
            tex.SetPixels32(p.Pixels);
            tex.Apply(true,true);
            return tex;
        }

        internal static void Draw(int icon,float x,float y,float size,Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (!Cache.TryGetValue(icon,out var tex) || tex==null) Cache[icon]=tex=Make(icon);
            var before=GUI.color;
            GUI.color=before*color;
            GUI.DrawTexture(new Rect(x,y,size,size),tex);
            GUI.color=before;
        }

        internal static void Release()
        {
            foreach(var t in Cache.Values) if (t!=null) Object.Destroy(t);
            Cache.Clear();
        }
    }
}
