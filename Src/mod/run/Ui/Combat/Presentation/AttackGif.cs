using System.Text;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>不依赖外部程序的 GIF89a 动图。全片共用调色板，避免静止背景逐帧变色。</summary>
internal sealed class AttackGif(int width, int height)
{
    internal const int Fps = 30;
    private readonly List<ushort[]> _frames = [];
    private readonly int[] _counts = new int[32768];

    internal void AddFrame(byte[] rgb)
    {
        var pixels = new ushort[width * height];
        for (int i = 0, j = 0; i < pixels.Length; i++, j += 3)
        {
            ushort color = (ushort)(((rgb[j] >> 3) << 10) | ((rgb[j+1] >> 3) << 5) | (rgb[j+2] >> 3));
            pixels[i] = color;
            _counts[color]++;
        }
        _frames.Add(pixels);
    }

    private static int Channel(int color, int shift) => (color >> shift) & 31;

    // 依像素权重沿跨度最大的颜色通道对半分箱，最多 256 种颜色。
    private byte[] Palette(BinaryWriter writer)
    {
        var lut = new byte[_counts.Length];
        var colors = Enumerable.Range(0, _counts.Length).Where(c => _counts[c] > 0).ToArray();
        var boxes = new PriorityQueue<(int[] Colors, int Axis, int Count), double>();
        void Enqueue(int[] group)
        {
            int axis = 0, range = 0;
            for (int s = 0; s <= 10; s += 5)
            {
                int span = group.Max(c => Channel(c,s)) - group.Min(c => Channel(c,s));
                if (span > range) { axis = s; range = span; }
            }
            int count = group.Sum(c => _counts[c]);
            boxes.Enqueue((group,axis,count), -range * Math.Sqrt(count));
        }
        Enqueue(colors);
        while (boxes.Count < Math.Min(256,colors.Length))
        {
            var (group,axis,count) = boxes.Dequeue();
            Array.Sort(group, (a,b) => Channel(a,axis).CompareTo(Channel(b,axis)));
            int half = (count+1)/2, cut = 0;
            while (cut < group.Length-1 && half > 0) half -= _counts[group[cut++]];
            Enqueue(group[..cut]);
            Enqueue(group[cut..]);
        }
        var palette = new byte[768];
        int index = 0;
        while (boxes.TryDequeue(out var box, out _))
        {
            foreach (int color in box.Colors) lut[color] = (byte)index;
            for (int ch = 0; ch < 3; ch++)
            {
                long sum = box.Colors.Sum(c => (long)Channel(c,10-5*ch)*_counts[c]);
                palette[index*3+ch] = (byte)Math.Round(sum * 255.0 / (31.0*box.Count));
            }
            index++;
        }
        writer.Write(palette);
        return lut;
    }

    internal void Save(string path)
    {
        string temp = path + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new BinaryWriter(stream, Encoding.ASCII))
            {
                writer.Write("GIF89a"u8);
                writer.Write((ushort)width);
                writer.Write((ushort)height);
                writer.Write(new byte[] { 0xf7, 0, 0 });
                var lut = Palette(writer);
                writer.Write(new byte[] { 0x21, 0xff, 11 });
                writer.Write("NETSCAPE2.0"u8);
                writer.Write(new byte[] { 3,1,0,0,0 });
                var dictionary = new Dictionary<int,int>(4096);
                for (int i = 0; i < _frames.Count;)
                {
                    int start = i++;
                    // 连续相同的帧共用画面，按首尾时间戳计算总停留时间。
                    while (i < _frames.Count && _frames[start].AsSpan().SequenceEqual(_frames[i])) i++;
                    int delay = (i*100+Fps/2)/Fps - (start*100+Fps/2)/Fps;
                    writer.Write(new byte[] { 0x21,0xf9,4,4 });
                    writer.Write((ushort)delay);
                    writer.Write(new byte[] { 0,0,0x2c,0,0,0,0 });
                    writer.Write((ushort)width);
                    writer.Write((ushort)height);
                    writer.Write(new byte[] { 0,8 });
                    WriteLzw(writer, _frames[start], lut, dictionary);
                }
                writer.Write((byte)0x3b);
            }
            File.Move(temp,path);
        }
        finally { File.Delete(temp); }
    }

    private static void WriteLzw(BinaryWriter writer, ushort[] pixels, byte[] lut, Dictionary<int,int> codes)
    {
        const int clear = 256, end = 257;
        codes.Clear();
        int next = 258, bits = 9, buffer = 0, used = 0, length = 0;
        var block = new byte[255];
        void Flush()
        {
            writer.Write((byte)length);
            writer.Write(block,0,length);
            length = 0;
        }
        void Emit(int code)
        {
            buffer |= code << used;
            used += bits;
            while (used >= 8)
            {
                block[length++] = (byte)buffer;
                if (length == 255) Flush();
                buffer >>= 8;
                used -= 8;
            }
            // 解码器读完当前码字才补上一个词条。
            if (next == (1 << bits) && bits < 12) bits++;
        }
        Emit(clear);
        int prefix = lut[pixels[0]];
        for (int i = 1; i < pixels.Length; i++)
        {
            int color = lut[pixels[i]];
            int key = (prefix << 8) | color;
            if (codes.TryGetValue(key,out int existing)) { prefix = existing; continue; }
            Emit(prefix);
            if (next < 4096) codes.Add(key,next++);
            else
            {
                Emit(clear);
                codes.Clear();
                next = 258;
                bits = 9;
            }
            prefix = color;
        }
        Emit(prefix);
        Emit(end);
        if (used > 0) block[length++] = (byte)buffer;
        if (length > 0) Flush();
        writer.Write((byte)0);
    }
}
