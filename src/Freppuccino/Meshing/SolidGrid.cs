using System.Numerics;
using System.Runtime.InteropServices;

namespace Freppuccino.Meshing;

public sealed class SolidGrid
{
    public const int MaxDepth = 5;
    const int Budget = 2_000_000;
    public int X { get; }
    public int Y { get; }
    public int Z { get; }
    public float Step { get; }
    public int Depth { get; private set; }
    public int Count => data.Length;
    readonly Vector4[] data;

    public SolidGrid(SolidField field, Vector3 half, float tolerance)
    {
        Step = MathF.Max(half.X, MathF.Max(half.Y, half.Z)) / 16;
        int Size(float radius) => 8 + 2 * (int)MathF.Ceiling(radius / Step);
        X = Size(half.X);
        Y = Size(half.Y);
        Z = Size(half.Z);
        var origin = new Vector3(X, Y, Z) * (-0.5f * Step);
        int stride = X + 1, layer = stride * (Y + 1);
        float[] samples = new float[layer * (Z + 1)];
        Parallel.For(0, Z + 1, z =>
        {
            for (int y = 0; y <= Y; ++y)
                for (int x = 0; x <= X; ++x)
                    samples[x + y * stride + z * layer] = field.Distance(origin + new Vector3(x, y, z) * Step);
        });
        var slices = new List<Vector4>[Z * Y];
        var roots = new Vector4[X * Y * Z];
        int total;
        for (Depth = MaxDepth; ; Depth--)
        {
            total = roots.Length;
            Parallel.For(0, slices.Length, row =>
            {
                int z = row / Y, y = row % Y;
                var slice = slices[row] = new();
                Span<float> corners = stackalloc float[8];
                for (int x = 0; x < X; ++x)
                {
                    int i = x + y * stride + z * layer;
                    for (int j = 0; j < 8; j++)
                        corners[j] = samples[i + (j & 1) + ((j >> 1) & 1) * stride + (j >> 2) * layer];
                    roots[x + X * (y + Y * z)] = Cell(origin + new Vector3(x, y, z) * Step, Step, Depth, corners, slice);
                    if (Volatile.Read(ref total) > Budget) return;
                }
            });
            if (total <= Budget) break;
        }
        data = new Vector4[total];
        int start = roots.Length;
        for (int row = 0; row < slices.Length; row++)
        {
            var slice = slices[row];
            for (int i = row * X; i < (row + 1) * X; i++) data[i] = Relocate(roots[i], start);
            for (int i = 0; i < slice.Count; i++) data[start + i] = Relocate(slice[i], start);
            start += slice.Count;
        }

        Vector4 Cell(Vector3 p, float step, int depth, ReadOnlySpan<float> d, List<Vector4> cells)
        {
            if (depth == 0 || MathF.Abs(d[0]) > 1.8f * step) return Pack(d, step);
            float h = step * 0.5f;
            float mid = field.Distance(p + new Vector3(h));
            if (MathF.Abs(mid) > 1.1f * step) return Pack(d, step);
            Span<float> grid = stackalloc float[27];
            for (int j = 0; j < 8; j++)
                grid[2 * ((j & 1) + 3 * ((j >> 1) & 1) + 9 * (j >> 2))] = d[j];
            grid[13] = mid;
            float error = 0;
            for (int k = 1; k < 27; k++)
            {
                int x = k % 3, y = k / 3 % 3, z = k / 9;
                if (((x | y | z) & 1) == 0 || k == 13) continue;
                grid[k] = field.Distance(p + new Vector3(x, y, z) * h);
            }
            for (int k = 1; k < 26; k++)
            {
                if (k % 3 == 1) error = MathF.Max(error, MathF.Abs(grid[k] - 0.5f * (grid[k - 1] + grid[k + 1])));
                if (k / 3 % 3 == 1) error = MathF.Max(error, MathF.Abs(grid[k] - 0.5f * (grid[k - 3] + grid[k + 3])));
                if (k / 9 == 1) error = MathF.Max(error, MathF.Abs(grid[k] - 0.5f * (grid[k - 9] + grid[k + 9])));
            }
            if (error <= tolerance) return Pack(d, step);
            if (Interlocked.Add(ref total, 8) > Budget) return default;
            int first = cells.Count;
            for (int i = 0; i < 8; i++) cells.Add(default);
            Span<float> child = stackalloc float[8];
            for (int i = 0; i < 8; i++)
            {
                int x = i & 1, y = (i >> 1) & 1, z = i >> 2;
                for (int j = 0; j < 8; j++)
                    child[j] = grid[x + 3 * y + 9 * z + (j & 1) + 3 * ((j >> 1) & 1) + 9 * (j >> 2)];
                cells[first + i] = Cell(p + new Vector3(x, y, z) * h, h, depth - 1, child, cells);
            }
            return new Vector4(-1 - first, 0, 0, 0);
        }
    }

    static Vector4 Relocate(Vector4 v, int offset) => v.X < 0 ? new Vector4(v.X - offset, 0, 0, 0) : v;

    static Vector4 Pack(ReadOnlySpan<float> d, float step)
    {
        bool far = MathF.Abs(d[0]) > 2 * step;
        float scale = (far ? 16 : 512) / step;
        int Q(float x) => Math.Clamp(2048 + (int)MathF.Round(x * scale), 0, 4095);
        int Pair(float a, float b) => Q(a) + 4096 * Q(b);
        int y = Pair(d[1], d[5]);
        return new Vector4(Pair(d[0], d[4]), far ? -1 - y : y, Pair(d[2], d[6]), Pair(d[3], d[7]));
    }

    public void Write(float[] destination, int texel) =>
        MemoryMarshal.Cast<Vector4, float>(data.AsSpan()).CopyTo(destination.AsSpan(texel * 4));
}
