using System;
using System.Collections.Generic;

namespace MapMarkers;

/// <summary>
/// Where the thin ice is. No game code. The marsh has over two hundred patches and the search asks at every spot, so
/// they're sorted into squares of the ground once, and a question only looks at the few patches of its own square.
/// </summary>
internal sealed class RoadIce
{
    private readonly record struct Box(float X0, float X1, float Y0, float Y1, float Z0, float Z1);

    private const float Square = 16f;
    private readonly Dictionary<long, List<Box>> squares = new();

    public int Count { get; private set; }

    public void Clear()
    {
        squares.Clear();
        Count = 0;
    }

    public void Add(float x0, float x1, float y0, float y1, float z0, float z1)
    {
        Count++;
        Box box = new(x0, x1, y0 - 1f, y1 + 1f, z0, z1); // you stand on it, not in it
        for (int column = At(x0); column <= At(x1); column++)
        {
            for (int line = At(z0); line <= At(z1); line++)
            {
                if (!squares.TryGetValue(Key(column, line), out List<Box>? here))
                    squares[Key(column, line)] = here = new List<Box>();
                here.Add(box);
            }
        }
    }

    public bool On(float x, float y, float z)
    {
        if (Count == 0 || !squares.TryGetValue(Key(At(x), At(z)), out List<Box>? here))
            return false;
        foreach (Box b in here)
        {
            if (x >= b.X0 && x <= b.X1 && z >= b.Z0 && z <= b.Z1 && y >= b.Y0 && y <= b.Y1)
                return true;
        }
        return false;
    }

    private static int At(float v) => (int)MathF.Floor(v / Square);
    private static long Key(int column, int line) => (long)column << 32 | (uint)line;
}
