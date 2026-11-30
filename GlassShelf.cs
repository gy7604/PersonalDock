using System;
using System.Windows;
using System.Windows.Media;

internal sealed class GlassShelf : FrameworkElement
{
    public bool Light;

    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth, h=ActualHeight;
        if (w<2 || h<4) return;
        double back=h*.39, inset=Math.Min(w*.12,h*.30), lip=h-3;
        var surface=new StreamGeometry();
        using (var g=surface.Open()) {
            g.BeginFigure(new Point(inset,back),true,true);
            g.LineTo(new Point(w-inset,back),true,false);
            g.LineTo(new Point(w-1,lip),true,false);
            g.LineTo(new Point(1,lip),true,false);
        }
        var glass=new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(0,1) };
        glass.GradientStops.Add(new GradientStop(Light ? Color.FromArgb(216,225,239,249) : Color.FromArgb(194,96,117,135),0));
        glass.GradientStops.Add(new GradientStop(Light ? Color.FromArgb(160,191,207,226) : Color.FromArgb(164,50,65,81),.38));
        glass.GradientStops.Add(new GradientStop(Light ? Color.FromArgb(181,211,219,237) : Color.FromArgb(177,73,85,104),1));
        var rim=new Pen(new SolidColorBrush(Color.FromArgb(155,231,247,255)),1);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(205,179,204,223),Color.FromArgb(135,62,78,99),90),
            null,new Rect(1,lip,w-2,h-lip),1,1);
        dc.DrawGeometry(glass,rim,surface);
    }
}
