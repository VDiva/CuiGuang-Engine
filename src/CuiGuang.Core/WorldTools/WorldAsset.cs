namespace CuiGuang.Core;

public sealed record WorldAsset(WorldPlan Plan, ClimateComponent? Sky = null)
{
    public static WorldAsset Load(string path) => CreativeFile.Load<WorldAsset>(path, "cgworld").Validate();
    public void Save(string path) => CreativeFile.Save(path, "cgworld", Validate());

    WorldAsset Validate()
    {
        if (Plan == null || Sky != null && !Enum.IsDefined(Sky.Weather))
            throw new InvalidDataException("世界草图或天气设置无效。");
        Plan.Validate();
        return this;
    }

    public GameObject Apply(Scene scene, GameObject? target = null)
    {
        Validate();
        return WorldBuilder.Bake(scene, Plan, Sky, target?.Components.Any(c => c is WorldKitComponent) == true ? target : null);
    }
}
