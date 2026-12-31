using System;
using System.Numerics;
using CuiGuang;

public sealed class ShowcaseMotion : Behaviour
{
    public float Height = .25f;
    public float Speed = 2;
    Vector3 origin;
    float elapsed;
    void Start() => origin = transform.localPosition;
    void Update()
    {
        elapsed += Time.deltaTime;
        transform.localPosition = origin + Vector3.UnitY * (Height * MathF.Sin(elapsed * Speed));
    }
}
