using System.IO;
using System.Text;

static class TestVideo
{
    // Two seconds of 24-bit color bands, long enough to cross a 256 KiB package block.
    public static void Write(string path)
    {
        const int width=64,height=48,fps=20,frames=2*fps,size=width*height*3;
        using var output = File.Create(path);
        using var writer = new BinaryWriter(output);
        void Tag(string name) => writer.Write(Encoding.ASCII.GetBytes(name));
        void Ints(params int[] values) { foreach (int value in values) writer.Write(value); }
        void Chunk(string name, Action data)
        {
            Tag(name);
            long at = output.Position;
            writer.Write(0);
            data();
            long end = output.Position;
            output.Position=at;
            writer.Write((int)(end-at-4));
            output.Position=end;
        }
        Chunk("RIFF",() =>
        {
            Tag("AVI ");
            Chunk("LIST",() =>
            {
                Tag("hdrl");
                Chunk("avih",() => Ints(1000000/fps,size*fps,0,16,frames,0,1,size,width,height,0,0,0,0));
                Chunk("LIST",() =>
                {
                    Tag("strl");
                    Chunk("strh",() =>
                    {
                        Tag("vids"); Tag("DIB ");
                        Ints(0,0,0,1,fps,0,frames,size,-1,0,0,width | height<<16);
                    });
                    Chunk("strf",() => Ints(40,width,height,1 | 24<<16,0,size,0,0,0,0));
                });
            });
            Chunk("LIST",() =>
            {
                Tag("movi");
                for (int i=0;i<frames;i++) Chunk("00db",() =>
                {
                    for (int y=0;y<height;y++)
                    for (int x=0;x<width;x++)
                    {
                        writer.Write((byte)(x*4+i*12));
                        writer.Write((byte)(y*5));
                        writer.Write((byte)(255-i*12));
                    }
                });
            });
            Chunk("idx1",() =>
            {
                for (int i=0;i<frames;i++) { Tag("00db"); Ints(16,4+i*(size+8),size); }
            });
        });
    }
}
