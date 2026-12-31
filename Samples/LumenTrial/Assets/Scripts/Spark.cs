using CuiGuang;
using CuiGuang.Core;
using System;
using System.Numerics;
using System.Collections;

public sealed class Spark : Behaviour
{
    public float Brightness = 1.9f;
    public Vector3 JumpColor = new(1f,.62f,.16f);
    Vector3 original;
    void Awake() => original = new(gameObject.Tint.X,gameObject.Tint.Y,gameObject.Tint.Z);
    void Start() { Debug.Log("Spark started"); StartCoroutine(Ready()); }
    IEnumerator Ready() { yield return new WaitForSeconds(.05f); Debug.Log("Ready"); }
    void Update()
    {
        var jumping = GetComponent<RigidBodyComponent>() is {Grounded:false};
        gameObject.Tint = new Vector4(jumping ? JumpColor : original,1);
        if (GetComponent<PointLightComponent>() is { } lamp)
            lamp.Intensity = Brightness + .2f * MathF.Sin(Time.time*4);
    }
    void OnTriggerEnter(GameObject other) => Debug.Log("Collected " + other.Name);
    void OnDestroy() => Debug.Log("Spark stopped");
}
public sealed class TrialPlugin : IGamePlugin
{
    public void OnLoad(Scene scene)
    {
        Debug.Log("Trial plugin loaded");
        foreach (var owner in scene.Objects)
        {
            if (owner.Name != "界面与输入") continue;
            foreach (var rule in owner.GetComponents<VisualLogicComponent>())
                if (rule.Event == EventKind.KeyPress && rule.Key == "R" && rule.Action == GameAction.Restart) return;
            owner.Add(new VisualLogicComponent { Event = EventKind.KeyPress, Key = "R", Action = GameAction.Restart });
            return;
        }
    }
    public void OnFrame(float deltaTime) { }
    public void OnUnload() => Debug.Log("Trial plugin unloaded");
}
