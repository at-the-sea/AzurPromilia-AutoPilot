using OpenCvSharp;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Globalization;

namespace Apn.Core;

// Region values are fractions of the effective image. Template height is given
// at the sampled reference height, not at a fixed monitor resolution.
public record Region(double X,double Y,double Width,double Height)
{
    public Box Pixels(Box area) => new Box(
        area.X+(int)Math.Round(area.Width*X),area.Y+(int)Math.Round(area.Height*Y),
        (int)Math.Round(area.Width*Width),(int)Math.Round(area.Height*Height))
        .Crop(area.X+area.Width,area.Y+area.Height);
}
public record Feature(Region Area,string? Template=null,double Threshold=0.86,int ReferenceHeight=1080,
    string? Color=null,int Tolerance=18,string? Text=null,string[]? Exclude=null);

public sealed class Vision : IDisposable
{
    readonly Dictionary<string,Feature> features;
    readonly Dictionary<string,Mat> images=[];
    readonly Dictionary<string,Pixel?> values=[];
    readonly Dictionary<Region,string> texts=[];
    readonly InferenceSession? ocr;
    readonly string[] alphabet=[];
    long sequence=-1;

    public Vision(string directory,Dictionary<string,Feature> rules)
    {
        features=rules;
        foreach(var (id,rule) in features)
        {
            if(rule.Template is not { } name || Path.GetFileName(name)!=name) continue;
            var source=Cv2.ImRead(Path.Combine(directory,name),ImreadModes.Color);
            if(source.Empty()) source.Dispose();
            else images.Add(id,source);
        }
        var model=Path.Combine(directory,"ocr.onnx");
        var dictionary=Path.Combine(directory,"alphabet.txt");
        if(File.Exists(model) && File.Exists(dictionary))
        {
            alphabet=["",..File.ReadAllLines(dictionary)];
            ocr=new(model);
        }
    }

    public Pixel? Find(string id,Frame frame,Mat bgr)
    {
        if(sequence!=frame.Sequence)
        {
            values.Clear();
            texts.Clear();
            sequence=frame.Sequence;
        }
        if(values.TryGetValue(id,out var result)) return result;
        if(!features.TryGetValue(id,out var rule)) return null;
        var box=rule.Area.Pixels(frame.Content);
        using var roi=new Mat(bgr,box.Rect);
        if(rule.Color is { } html && int.TryParse(html.TrimStart('#'),NumberStyles.HexNumber,null,out var color))
        {
            int b=color&255,g=(color>>8)&255,r=(color>>16)&255,t=Math.Clamp(rule.Tolerance,0,80);
            using var mask=new Mat();
            Cv2.InRange(roi,new Scalar(b-t,g-t,r-t),new Scalar(b+t,g+t,r+t),mask);
            var mass=Cv2.Moments(mask,true);
            if(mass.M00>0 && mass.M00/(box.Width*box.Height)>=Math.Clamp(rule.Threshold,0,1))
                result=new(box.X+(int)(mass.M10/mass.M00),box.Y+(int)(mass.M01/mass.M00));
        }
        else if(images.TryGetValue(id,out var source))
        {
            double scale=(double)frame.Content.Height/Math.Max(1,rule.ReferenceHeight);
            int width=Math.Max(1,(int)Math.Round(source.Width*scale)),height=Math.Max(1,(int)Math.Round(source.Height*scale));
            if(width<=roi.Width && height<=roi.Height)
            {
                using var icon=new Mat();
                Cv2.Resize(source,icon,new Size(width,height));
                using var score=new Mat();
                Cv2.MatchTemplate(roi,icon,score,TemplateMatchModes.SqDiffNormed);
                Cv2.MinMaxLoc(score,out var min,out _,out var where,out _);
                if(1-min>=Math.Clamp(rule.Threshold,0,1))
                    result=new(box.X+where.X+width/2,box.Y+where.Y+height/2);
            }
        }
        else if(rule.Text is { } text && ocr!=null)
        {
            if(!texts.TryGetValue(rule.Area,out string? value)) texts[rule.Area]=value=Read(roi,ocr);
            if(TextMatch.Is(value,text,rule.Exclude)) result=box.Center;
        }
        return values[id]=result;
    }

    // CTC, NCHW BGR float normalized to [-1,1], logits [1,T,C], blank = 0.
    string Read(Mat roi,InferenceSession model)
    {
        var input=model.InputMetadata.First();
        var dims=input.Value.Dimensions;
        int h=dims[2]>0?dims[2]:48;
        int w=dims[3]>0?dims[3]:Math.Clamp(h*roi.Width/roi.Height,8,1024);
        using var scaled=new Mat();
        Cv2.Resize(roi,scaled,new Size(w,h));
        var tensor=new DenseTensor<float>([1,3,h,w]);
        for(int y=0;y<h;y++) for(int x=0;x<w;x++)
        {
            var pixel=scaled.At<Vec3b>(y,x);
            for(int c=0;c<3;c++) tensor[0,c,y,x]=pixel[c]/127.5f-1;
        }
        using var outputs=model.Run([NamedOnnxValue.CreateFromTensor(input.Key,tensor)]);
        var scores=outputs.First().AsTensor<float>();
        int last=0;
        var result=new System.Text.StringBuilder();
        for(int t=0;t<scores.Dimensions[1];t++)
        {
            int best=0;
            for(int c=1;c<scores.Dimensions[2];c++) if(scores[0,t,c]>scores[0,t,best]) best=c;
            if(best!=last && best<alphabet.Length) result.Append(alphabet[best]);
            last=best;
        }
        return result.ToString();
    }

    public void Dispose()
    {
        foreach(var image in images.Values) image.Dispose();
        ocr?.Dispose();
    }
}
