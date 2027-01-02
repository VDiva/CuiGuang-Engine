// Compiled with Scene.hlsl to share its surface outputs, tint and normal math.
Surface VSSpriteBatch(Vertex v, uint id : SV_InstanceID, uint vertexId : SV_VertexID)
{
    Pose pose = Instances[InstanceOffset + id];
    Surface o = vertexSurface(v, pose.World, pose.Normal, pose.Tint, vertexId);
    // The normal transform takes only xyz from mul(float4(v.Normal,0), ...).
    // PackSpriteData uses the final row for UV and the w column for lighting mode.
    float4 uv = pose.Normal[3];
    o.UV = v.UV * uv.xy + uv.zw;
    o.UV2 = o.UV;
    // Sprites have no wave compression. Send the difference from the
    // batch's default lighting flag in this otherwise zero interpolator.
    o.Compression = pose.Normal[0].w - Swell.y;
    return o;
}
