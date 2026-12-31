using N = System.Numerics;
using System.Text.Json.Serialization;

namespace UnityEngine;

public struct Vector2(float x, float y)
{
    public float x = x, y = y;
    public static Vector2 zero => default;
    public static Vector2 one => new(1, 1);
    public float magnitude => MathF.Sqrt(sqrMagnitude);
    public float sqrMagnitude => x*x + y*y;
    [JsonIgnore] public Vector2 normalized => magnitude > 1e-5f ? this / magnitude : zero;
    public static implicit operator N.Vector2(Vector2 v) => new(v.x, v.y);
    public static implicit operator Vector2(N.Vector2 v) => new(v.X, v.Y);
    public static implicit operator Vector3(Vector2 v) => new(v.x, v.y);
    public static implicit operator Vector2(Vector3 v) => new(v.x, v.y);
    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.x+b.x, a.y+b.y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x-b.x, a.y-b.y);
    public static Vector2 operator *(Vector2 a, float b) => new(a.x*b, a.y*b);
    public static Vector2 operator /(Vector2 a, float b) => new(a.x/b, a.y/b);
    public static float Distance(Vector2 a, Vector2 b) => (a-b).magnitude;
}

public struct Vector3(float x, float y, float z = 0)
{
    public float x = x, y = y, z = z;
    public static Vector3 zero => default;
    public static Vector3 one => new(1,1,1);
    public static Vector3 forward => new(0,0,1);
    public static Vector3 back => new(0,0,-1);
    public static Vector3 up => new(0,1,0);
    public static Vector3 down => new(0,-1,0);
    public static Vector3 left => new(-1,0,0);
    public static Vector3 right => new(1,0,0);
    public float magnitude => MathF.Sqrt(sqrMagnitude);
    public float sqrMagnitude => x*x + y*y + z*z;
    [JsonIgnore] public Vector3 normalized => magnitude > 1e-5f ? this / magnitude : zero;
    public void Normalize() => this = normalized;
    public static implicit operator N.Vector3(Vector3 v) => new(v.x,v.y,v.z);
    public static implicit operator Vector3(N.Vector3 v) => new(v.X,v.Y,v.Z);
    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x+b.x,a.y+b.y,a.z+b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x,a.y-b.y,a.z-b.z);
    public static Vector3 operator -(Vector3 a) => new(-a.x,-a.y,-a.z);
    public static Vector3 operator *(Vector3 a, float b) => new(a.x*b,a.y*b,a.z*b);
    public static Vector3 operator *(float b, Vector3 a) => a*b;
    public static Vector3 operator /(Vector3 a, float b) => new(a.x/b,a.y/b,a.z/b);
    public static bool operator ==(Vector3 a, Vector3 b) => (a-b).sqrMagnitude < 1e-10f;
    public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
    public override bool Equals(object? obj) => obj is Vector3 v && x.Equals(v.x) && y.Equals(v.y) && z.Equals(v.z);
    public override int GetHashCode() => HashCode.Combine(x,y,z);
    public override string ToString() => $"({x}, {y}, {z})";
    public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b-a)*Mathf.Clamp01(t);
    public static float Distance(Vector3 a, Vector3 b) => (a-b).magnitude;
    public static float Dot(Vector3 a, Vector3 b) => N.Vector3.Dot(a,b);
    public static Vector3 Cross(Vector3 a, Vector3 b) => N.Vector3.Cross(a,b);
    public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x*b.x,a.y*b.y,a.z*b.z);
    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
    {
        var diff = target-current;
        float length = diff.magnitude;
        return length == 0 || length <= maxDistanceDelta ? target : current + diff * (maxDistanceDelta / length);
    }
}

public struct Quaternion(float x, float y, float z, float w)
{
    public float x=x, y=y, z=z, w=w;
    public static Quaternion identity => new(0,0,0,1);
    public static implicit operator N.Quaternion(Quaternion q) => new(q.x,q.y,q.z,q.w);
    public static implicit operator Quaternion(N.Quaternion q) => new(q.X,q.Y,q.Z,q.W);
    public static Quaternion operator *(Quaternion a, Quaternion b) => N.Quaternion.Multiply(a,b);
    public static Vector3 operator *(Quaternion a, Vector3 b) => N.Vector3.Transform(b,a);
    public static Quaternion Inverse(Quaternion rotation) => N.Quaternion.Inverse(rotation);
    public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => N.Quaternion.Slerp(a,b,Mathf.Clamp01(t));
    public static Quaternion Euler(Vector3 euler) => Euler(euler.x,euler.y,euler.z);
    public static Quaternion Euler(float x, float y, float z) =>
        N.Quaternion.CreateFromYawPitchRoll(y*Mathf.Deg2Rad,x*Mathf.Deg2Rad,z*Mathf.Deg2Rad);
    public static Quaternion LookRotation(Vector3 forward)
    {
        var dir = forward.normalized;
        return Euler(-MathF.Asin(Math.Clamp(dir.y,-1,1))*Mathf.Rad2Deg,MathF.Atan2(dir.x,dir.z)*Mathf.Rad2Deg,0);
    }
    public Vector3 eulerAngles
    {
        get
        {
            var m = N.Matrix4x4.CreateFromQuaternion(this);
            float cp = MathF.Sqrt(m.M31*m.M31 + m.M33*m.M33);
            float yaw = cp < 1e-6f ? 0 : MathF.Atan2(m.M31, m.M33);
            float roll = MathF.Atan2(m.M23*MathF.Sin(yaw)-m.M21*MathF.Cos(yaw),
                m.M11*MathF.Cos(yaw)-m.M13*MathF.Sin(yaw));
            return new Vector3(MathF.Atan2(-m.M32,cp),yaw,roll)*Mathf.Rad2Deg;
        }
    }
}

public static class Mathf
{
    public const float PI = MathF.PI, Deg2Rad = PI/180f, Rad2Deg = 180f/PI, Infinity = float.PositiveInfinity;
    public static int Clamp(int v,int lo,int hi) => Math.Clamp(v,lo,hi);
    public static float Clamp(float v,float lo,float hi) => Math.Clamp(v,lo,hi);
    public static float Clamp01(float value) => Math.Clamp(value,0,1);
    public static float Lerp(float a,float b,float t) => a + (b-a)*Clamp01(t);
    public static float MoveTowards(float current,float target,float maxDelta) =>
        MathF.Abs(target-current) <= maxDelta ? target : current + MathF.Sign(target-current)*maxDelta;
    public static float Abs(float x) => MathF.Abs(x);
    public static int Abs(int x) => Math.Abs(x);
    public static int Max(int a,int b) => Math.Max(a,b);
    public static int Min(int a,int b) => Math.Min(a,b);
    public static float Max(float a,float b) => Math.Max(a,b);
    public static float Min(float a,float b) => Math.Min(a,b);
    public static int FloorToInt(float x) => (int)MathF.Floor(x);
    public static int CeilToInt(float x) => (int)MathF.Ceiling(x);
    public static int RoundToInt(float x) => (int)MathF.Round(x);
    public static float Sin(float x) => MathF.Sin(x);
    public static float Cos(float x) => MathF.Cos(x);
    public static float Sqrt(float x) => MathF.Sqrt(x);
    public static float Pow(float x,float y) => MathF.Pow(x,y);
    public static float Atan2(float y,float x) => MathF.Atan2(y,x);
    public static bool Approximately(float a,float b) =>
        MathF.Abs(a-b) < MathF.Max(1e-6f*MathF.Max(MathF.Abs(a),MathF.Abs(b)),float.Epsilon*8);
}
