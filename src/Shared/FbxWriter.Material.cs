using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.Modeling;

internal static partial class FbxWriter
{
    sealed partial class Export
    {
        readonly Dictionary<int,long> materialIds = [];
        readonly Dictionary<Image,long> textureIds = [];
        long materialBytes;
        long MaterialId(Material? material)
        {
            int index = material?.LogicalIndex ?? -1;
            if (materialIds.TryGetValue(index, out long id)) return id;
            materialIds[index] = id = Id();
            var record = objects.Add("Material", id, Name(material?.Name ?? $"Material{index+1}", "Material"), "");
            record.Add("Version",102);
            record.Add("ShadingModel","phong");
            record.Add("MultiLayer",0);
            var props = record.Add("Properties70");
            var diffuse = material?.FindChannel("BaseColor") ?? material?.FindChannel("Diffuse");
            var mr = material?.FindChannel("MetallicRoughness");
            var emission = material?.FindChannel("Emissive");
            var normal = material?.FindChannel("Normal");
            var ao = material?.FindChannel("Occlusion");
            var color = diffuse?.Color ?? Vector4.One;
            var glow = emission?.Color ?? Vector4.Zero;
            double metal = mr?.GetFactor("MetallicFactor") ?? 0;
            double roughness = mr?.GetFactor("RoughnessFactor") ?? .65f;
            double shine = 100 * (1-roughness) * (1-roughness);
            props.Vector("DiffuseColor","Color",new(color.X,color.Y,color.Z),"A");
            props.Property("DiffuseFactor","Number",1d,"","A");
            props.Property("Opacity","double",(double)color.W,"Number");
            props.Vector("TransparentColor","Color",Vector3.One,"A");
            props.Property("TransparencyFactor","Number",1d-color.W,"","A");
            props.Vector("EmissiveColor","Color",new(glow.X,glow.Y,glow.Z),"A");
            props.Property("EmissiveFactor","Number",(double)(emission?.GetFactor("EmissiveStrength") ?? 1),"","A");
            props.Property("BumpFactor","Number",(double)(normal?.GetFactor("NormalScale") ?? 1),"","A");
            props.Property("Shininess","double",shine,"Number");
            props.Property("ShininessExponent","Number",shine,"","A");
            props.Property("ReflectionFactor","Number",metal,"","A");
            // Also store the explicit PBR factors for readers that do not
            // infer them from the legacy Phong representation.
            props.Property("Metalness","Number",metal,"","AU");
            props.Property("Roughness","Number",roughness,"","AU");
            props.Property("AmbientOcclusion","Number",(double)(ao?.GetFactor("OcclusionStrength") ?? 1),"","AU");
            props.Property("cuiguangDoubleSided","int",material?.DoubleSided == true ? 1 : 0,"Integer","U");
            props.Property("cuiguangAlphaMode","int",material?.Alpha switch
                { AlphaMode.MASK => 1, AlphaMode.BLEND => 2, _ => 0 },"Integer","U");
            props.Property("cuiguangAlphaCutoff","double",(double)(material?.AlphaCutoff ?? .5f),"Number","U");
            // FBX readers can use the standard channels above. Keep the native
            // graph and maps as a binary user property without base64 expansion.
            if (Core.EmbeddedMaterial.Read(material) is { } data)
            {
                if ((materialBytes += data.Length) > 128L << 20)
                    throw new InvalidDataException("FBX 内嵌材质超过 128 MiB。");
                props.Add("P", "cuiguangMaterial", "Blob", "", "U", data.Length).Add("BinaryData", data);
                if (Core.EmbeddedMaterial.ReadSource(material) is { } link)
                {
                    props.Add("P", "cuiguangSourceId", "Blob", "", "U", 16).Add("BinaryData", link.Id.ToByteArray());
                    props.Property("cuiguangSourceSlot", "int", link.Slot, "Integer", "U");
                }
            }
            ConnectTexture(diffuse,"DiffuseColor");
            ConnectTexture(normal,"NormalMap");
            ConnectTexture(emission,"EmissiveColor");
            ConnectTexture(mr,"Roughness");
            ConnectTexture(mr,"Metalness");
            ConnectTexture(ao,"AmbientOcclusion");
            return id;

            void ConnectTexture(MaterialChannel? channel, string property)
            {
                if (channel?.Texture is not { } texture) return;
                var image = texture.PrimaryImage;
                if (image.Content.IsExtendedFormat && texture.FallbackImage != null) image = texture.FallbackImage;
                if (textureIds.TryGetValue(image, out long existing))
                {
                    Link(existing,id,property);
                    return;
                }
                if (!image.Content.IsPng && !image.Content.IsJpg)
                    throw new InvalidDataException("FBX 内嵌贴图需要 PNG 或 JPEG。");
                // Names are labels, never host file paths or extraction paths.
                string filename = $"Image{image.LogicalIndex}" + (image.Content.IsPng ? ".png" : ".jpg");
                string media = Name(filename,"Video");
                long video = Id();
                var content = objects.Add("Video",video,media,"Clip");
                content.Add("Type","Clip");
                content.Add("Properties70").Property("Path","KString",filename,"XRefUrl");
                content.Add("UseMipMap",0);
                content.Add("Filename",filename);
                content.Add("RelativeFilename",filename);
                content.Add("Content",image.Content.Content.ToArray());
                long map = Id();
                textureIds.Add(image,map);
                string name = Name(image.Name ?? filename,"Texture");
                var tex = objects.Add("Texture",map,name,"");
                tex.Add("Type","TextureVideoClip");
                tex.Add("Version",202);
                tex.Add("TextureName",name);
                tex.Add("Properties70").Property("UVSet","KString","UVMap");
                tex.Add("Media",media);
                tex.Add("FileName",filename);
                tex.Add("RelativeFilename",filename);
                tex.Add("ModelUVTranslation",0d,0d);
                tex.Add("ModelUVScaling",1d,1d);
                tex.Add("Texture_Alpha_Source","Black");
                tex.Add("Cropping",0,0,0,0);
                Link(video,map);
                Link(map,id,property);
            }
        }
    }
}
