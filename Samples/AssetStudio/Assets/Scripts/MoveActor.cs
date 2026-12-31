using CuiGuang;
using System.Numerics;

public class MoveActor : Behaviour
{
    public float Speed = 5f;
    void Start() => Debug.Log("游戏开始");
    void Update()
    {
        var direction = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
        if (direction.LengthSquared() > 1) direction = Vector3.Normalize(direction);
        transform.Translate(direction * Speed * Time.deltaTime);
    }
}
