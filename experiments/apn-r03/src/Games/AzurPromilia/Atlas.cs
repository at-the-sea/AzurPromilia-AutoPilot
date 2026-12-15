using Apn.Core;
using OpenCvSharp;
using OpenCvSharp.Features2D;
using Box=Apn.Core.Box;

namespace Apn.AzurPromilia;

public record MapSpec(string Version,World Origin,double MetersPerPixel,Region BigMap,Region MiniMap,
    double MiniScale,Road[] Roads,Anchor[] Anchors)
{
    public static MapSpec Empty => new("local",new(0,0),1,new(.08,.12,.78,.76),new(.012,.02,.14,.249),1,[],[]);
    public World WorldAt(double x,double y) => new(Origin.X+x*MetersPerPixel,Origin.Y-y*MetersPerPixel);
    public Point2d AtlasAt(World point) => new((point.X-Origin.X)/MetersPerPixel,(Origin.Y-point.Y)/MetersPerPixel);
}

public readonly record struct Registration(double A,double B,double X,double Y)
{
    public Point2d Project(Pixel p) => new(A*p.X-B*p.Y+X,B*p.X+A*p.Y+Y);
    public Pixel Invert(Point2d p)
    {
        double dx=p.X-X,dy=p.Y-Y,d=A*A+B*B;
        return new((int)Math.Round((A*dx+B*dy)/d),(int)Math.Round((A*dy-B*dx)/d));
    }
}

public sealed class Atlas : IDisposable
{
    public readonly MapSpec Spec;
    readonly Mat image;
    readonly Mat descriptors=new();
    readonly KeyPoint[] keys;
    readonly SIFT sift=SIFT.Create(5000);
    public Atlas(string directory,MapSpec spec)
    {
        Spec=spec;
        var path=Path.Combine(directory,"map.png");
        if(!File.Exists(path)) throw new InvalidDataException("未导入新芽山谷 map.png");
        image=Cv2.ImRead(path,ImreadModes.Grayscale);
        if(image.Empty() || spec.MetersPerPixel<=0) throw new InvalidDataException("底图或地图比例无效");
        sift.DetectAndCompute(image,null,out keys,descriptors);
        if(keys.Length<4) throw new InvalidDataException("底图缺少可用特征");
    }

    public Registration? Register(Mat gray,Box area)
    {
        using var crop=new Mat(gray,area.Rect);
        using var d=new Mat();
        sift.DetectAndCompute(crop,null,out var k,d);
        if(k.Length<4) return null;
        using var matcher=new BFMatcher(NormTypes.L2);
        var pairs=matcher.KnnMatch(d,descriptors,2).Where(p=>p.Length==2 && p[0].Distance<.74*p[1].Distance)
            .Select(p=>p[0]).ToArray();
        if(pairs.Length<4) return null;
        using var src=InputArray.Create(pairs.Select(p=>k[p.QueryIdx].Pt+new Point2f(area.X,area.Y)).ToArray());
        using var dst=InputArray.Create(pairs.Select(p=>keys[p.TrainIdx].Pt).ToArray());
        using var mask=new Mat();
        using var matrix=Cv2.EstimateAffinePartial2D(src,dst,mask);
        if(matrix==null || matrix.Empty() || mask.CountNonZero()<4) return null;
        var result=new Registration(matrix.At<double>(0,0),matrix.At<double>(1,0),
            matrix.At<double>(0,2),matrix.At<double>(1,2));
        return result.A*result.A+result.B*result.B>0 ? result:null;
    }

    public World? Track(Mat gray,Box area,World near,int searchPixels)
    {
        int diameter=(int)(Math.Min(area.Width,area.Height)*Spec.MiniScale);
        if(diameter<8 || diameter>Math.Min(image.Width,image.Height)) return null;
        using var roi=new Mat(gray,area.Rect);
        using var patch=new Mat();
        Cv2.Resize(roi,patch,new Size(diameter,diameter));
        int radius=diameter/2;
        using var mask=new Mat(patch.Size(),MatType.CV_8UC1,Scalar.Black);
        mask.Circle(new Point(radius,radius),(int)(radius*.88),Scalar.White,-1);
        mask.Circle(new Point(radius,radius),radius/4,Scalar.Black,-1);
        var p=Spec.AtlasAt(near);
        int size=diameter+searchPixels*2;
        int x=Math.Max(0,(int)p.X-radius-searchPixels),y=Math.Max(0,(int)p.Y-radius-searchPixels);
        int w=Math.Min(size,image.Width-x),h=Math.Min(size,image.Height-y);
        if(w<diameter || h<diameter) return null;
        using var local=new Mat(image,new Rect(x,y,w,h));
        using var scores=new Mat();
        Cv2.MatchTemplate(local,patch,scores,TemplateMatchModes.CCoeffNormed,mask);
        Cv2.PatchNaNs(scores,-1);
        Cv2.MinMaxLoc(scores,out _,out var best,out _,out var found);
        if(!double.IsFinite(best) || best<.5) return null;
        scores.Circle(found,Math.Max(4,radius/6),new Scalar(-1),-1);
        Cv2.MinMaxLoc(scores,out _,out double other);
        if(best-other<.04) return null;
        return Spec.WorldAt(x+found.X+radius,y+found.Y+radius);
    }

    public void Dispose() { sift.Dispose(); image.Dispose(); descriptors.Dispose(); }
}

