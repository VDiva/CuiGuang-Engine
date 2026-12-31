cbuffer Shape : register(b4) { float4 points[4096]; }
struct V { float4 pos : SV_Position; float4 color : COLOR0; };
V VS(uint n : SV_VertexID) {
    V v;
    v.pos = float4(points[2*n].xy,0,1);
    v.color = points[2*n+1];
    return v;
}
float4 PS(V i) : SV_Target { return i.color; }
