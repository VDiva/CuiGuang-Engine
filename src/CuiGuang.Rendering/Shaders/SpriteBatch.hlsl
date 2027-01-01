// Compiled with Scene.hlsl to share its surface outputs, tint and normal math.
Surface VSSpriteBatch(Vertex v, uint id : SV_InstanceID, uint vertexId : SV_VertexID)
{
    Pose pose = Instances[InstanceOffset + id];
    Surface o = vertexSurface(v, pose.World, pose.Normal, pose.Tint, vertexId);
    // PackSpriteUV uses the final row, ignored by mul(float4(v.Normal,0), ...).
    float4 uv = pose.Normal[3];
    o.UV = v.UV * uv.xy + uv.zw;
    o.UV2 = o.UV;
    return o;
}
