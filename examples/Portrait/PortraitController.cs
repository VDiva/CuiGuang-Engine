using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

// Attach to the same object as the generated Skeleton2DComponent.
[RequireComponent(typeof(Skeleton2DComponent))]
public sealed class PortraitController : Behaviour
{
    Skeleton2DComponent actor = null!;

    void Start()
    {
        actor = GetComponent<Skeleton2DComponent>()!;
        if (actor.Asset.Length == 0) actor.Load("Assets/晴岚.cgrig2d", "待机");
    }

    void Update()
    {
        if (Input.GetKeyDown("J")) actor.Play("攻击");
        else if (Input.GetKeyDown("K")) actor.Play("挥手");
        else if (Input.GetKeyDown("L")) actor.Play("行走");
        else if (Input.GetKeyDown("I") || actor.Clip == "攻击" && !actor.Playing)
            actor.Play("待机");

        // IK targets use character-local pixels, before the object's world transform.
        if (Input.GetKey("H"))
        {
            Vector2 shoulder = actor.GetBonePosition("arm.L");
            float span = Vector2.Distance(actor.GetBonePosition("body"), actor.GetBonePosition("head"));
            actor.SetIkTarget("hand.L.target", shoulder + span * new Vector2(.65f, .22f));
        }
        else actor.ClearIkTarget("hand.L.target");
    }
}
