using System.Numerics;

namespace CuiGuang.Mathematics;

public struct Rect(float x, float y, float width, float height)
{
    public float x=x, y=y, width=width, height=height;
    public readonly float xMin => x;
    public readonly float yMin => y;
    public readonly float xMax => x+width;
    public readonly float yMax => y+height;
    public readonly Vector2 min => new(xMin,yMin);
    public readonly Vector2 max => new(xMax,yMax);
    public readonly Vector2 center => new(x+width*.5f,y+height*.5f);
    public readonly Vector2 size => new(width,height);
    public readonly bool Contains(Vector2 point) =>
        point.X>=xMin && point.X<xMax && point.Y>=yMin && point.Y<yMax;
}
