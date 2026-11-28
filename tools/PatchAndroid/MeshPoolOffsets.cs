using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

internal static class MeshPoolOffsets
{
    internal static void RebaseIndices(int[] indices, int count, int offset)
    {
        if (count <= 0) return;
        var buffer = indices.AsSpan(0, count);
        int i = 0;
        if (Vector128.IsHardwareAccelerated && count >= 16)
        {
            ref int first = ref MemoryMarshal.GetReference(buffer);
            var delta = Vector128.Create(offset);
            for (; i <= count - Vector128<int>.Count; i += Vector128<int>.Count)
                (Vector128.LoadUnsafe(ref first, (nuint)i) + delta).StoreUnsafe(ref first, (nuint)i);
        }
        for (; i < count; i++) buffer[i] += offset;
    }

    internal static void TranslateVertices(float[] vertices, int count, int x, int y, int z)
    {
        if (count <= 0 || (x | y | z) == 0) return;
        var buffer = vertices.AsSpan(0, checked(count * 3));
        int i = 0;
        float dx = x, dy = y, dz = z;
        if (Vector128.IsHardwareAccelerated && count >= 16)
        {
            ref float first = ref MemoryMarshal.GetReference(buffer);
            var xyzx = Vector128.Create(dx, dy, dz, dx);
            var yzxy = Vector128.Create(dy, dz, dx, dy);
            var zxyz = Vector128.Create(dz, dx, dy, dz);
            for (; i <= buffer.Length - 12; i += 12)
            {
                (Vector128.LoadUnsafe(ref first, (nuint)i) + xyzx).StoreUnsafe(ref first, (nuint)i);
                (Vector128.LoadUnsafe(ref first, (nuint)(i + 4)) + yzxy).StoreUnsafe(ref first, (nuint)(i + 4));
                (Vector128.LoadUnsafe(ref first, (nuint)(i + 8)) + zxyz).StoreUnsafe(ref first, (nuint)(i + 8));
            }
        }
        for (; i < buffer.Length; i += 3)
        {
            buffer[i] += dx;
            buffer[i + 1] += dy;
            buffer[i + 2] += dz;
        }
    }
}
