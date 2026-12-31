using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal static class SkyboxFacesChecks
{
    public static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException($"Skybox: {message}");
        }
        static void Reject(string[] paths, Func<string, TextureMap> read)
        {
            try { SkyboxFaces.Convert(paths, read); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Skybox: invalid input accepted");
        }

        // Encode a continuous direction field on all six faces. Comparing every
        // output texel also checks the wrap at +Z, corners, poles and face edges.
        string[] paths = ["sky_+Z.png", "sky_NY.png", "sky_front.png", "sky-pX.png", "sky_-x.png", "sky_UP.png"];
        const int size = 32;
        TextureMap DirectionMap(string path)
        {
            var bytes = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + .5f) * 2 / size - 1, v = 1 - (y + .5f) * 2 / size;
                Vector3 direction = path switch
                {
                    "sky_+Z.png" => new(-u, v, 1),
                    "sky_NY.png" => new(u, -1, -v),
                    "sky_front.png" => new(u, v, -1),
                    "sky-pX.png" => new(1, v, u),
                    "sky_-x.png" => new(-1, v, -u),
                    "sky_UP.png" => new(u, 1, v),
                    _ => throw new InvalidDataException(path)
                };
                Vector3 color = (Vector3.Normalize(direction) + Vector3.One) * 127.5f;
                int offset = 4 * (size * y + x);
                for (int c = 0; c < 3; c++) bytes[offset + c] = (byte)MathF.Round(color[c]);
                bytes[offset + 3] = 255;
            }
            return new(path, size, size, bytes);
        }

        var sky = SkyboxFaces.Convert(paths, DirectionMap);
        Require(sky.Valid && !sky.Radiance && sky.Width == 4 * size && sky.Height == 2 * size, "dimensions");
        for (int y = 0; y < sky.Height; y++)
        for (int x = 0; x < sky.Width; x++)
        {
            float latitude = (.5f - (y + .5f) / sky.Height) * MathF.PI;
            float azimuth = (x + .5f) * MathF.Tau / sky.Width;
            Vector3 direction = new(-MathF.Sin(azimuth) * MathF.Cos(latitude), MathF.Sin(latitude),
                MathF.Cos(azimuth) * MathF.Cos(latitude));
            int i = 4 * (y * sky.Width + x);
            Vector3 actual = new(sky.Bgra[i], sky.Bgra[i + 1], sky.Bgra[i + 2]);
            Require(sky.Bgra[i + 3] == 255 && Vector3.Distance(actual, (direction + Vector3.One) * 127.5f) < 4,
                $"orientation or edge at {x},{y}");
        }

        // Adjacent texels encode 1 and 4 using different RGBE exponents.
        string[] codes = ["px.hdr", "nx.hdr", "py.hdr", "ny.hdr", "pz.hdr", "nz.hdr"];
        var hdr = new TextureMap("ramp", 2, 2,
            [128,0,0,129, 128,0,0,131, 128,0,0,129, 128,0,0,131]) { Radiance = true };
        var result = SkyboxFaces.Convert(codes, _ => hdr);
        int at = 4 * (result.Width + 3);
        float value = MathF.ScaleB(result.Bgra[at], result.Bgra[at + 3] - 136);
        Require(result.Radiance && MathF.Abs(value - (1 + 3 * (.5f - MathF.Tan(MathF.PI / 8)))) < .01f,
            "linear HDR interpolation");
        var black = SkyboxFaces.Convert(codes, _ => new("black", 1, 1, new byte[4]) { Radiance = true });
        Require(black.Bgra.All(b => b == 0), "zero exponent");

        Reject(paths[..5], DirectionMap);
        Reject([.. paths[..5], "unknown.png"], DirectionMap);
        Reject([.. paths[..5], "other_right.png"], DirectionMap);
        Reject(paths, _ => new("rectangle", 2, 1, new byte[8]));
        Reject(paths, _ => new("truncated", 2, 2, new byte[4]));
        Reject(paths, p => p == paths[0] ? new("small", 1, 1, new byte[4]) : DirectionMap(p));
        Reject(paths, p => hdr with { Radiance = p == paths[0] });
        Console.WriteLine("PASS skybox face orientation, edges, HDR interpolation and invalid input");
    }
}
