namespace MoPLauncher.Patching;

// How far away a unit can be and still get a nameplate.
//
// The 5.4.8 client shows a nameplate for a unit within 41 yards of the player
// (measured in 3D) and has no setting for it; later clients got the
// nameplateMaxDistance console variable. The check, in the routine that
// decides whether a unit gets a nameplate (0x1406D74D0 in Wow-64.exe,
// 0x0084E9xx in Wow.exe), compares the squared distance with one number in
// the client's data, 1681 (41 squared), which nothing else reads. This patch
// writes another number there: the square of the distance from Settings.
//
// A shorter distance keeps plates of far-off packs, and of mobs on other
// floors more than that distance away, off the screen. An add-on can't do
// this itself: it is never told how far a plate's unit is.
//
// The number is found through the instruction that reads it. 0x00 bytes in
// the patterns are wildcards.
public static class NameplateDistance
{
    public const int DefaultYards = 41;
    public const int MinYards = 10;
    public const int MaxYards = 60;

    public static readonly byte[] X64 =
    [
        0xF3, 0x0F, 0x59, 0xC0,                         // mulss  xmm0, xmm0
        0xF3, 0x0F, 0x58, 0xC8,                         // addss  xmm1, xmm0
        0x0F, 0x2F, 0x0D, 0x00, 0x00, 0x00, 0x00,       // comiss xmm1, [rip+distance squared]
        0x77, 0x05,                                     // ja     too far
        0xBB, 0x01, 0x00, 0x00, 0x00,                   // mov    ebx, 1
        0x8B, 0xC3,                                     // mov    eax, ebx
    ];

    public static readonly byte[] X86 =
    [
        0xF3, 0x0F, 0x58, 0xC8,                         // addss  xmm1, xmm0
        0xF3, 0x0F, 0x10, 0x05, 0x00, 0x00, 0x00, 0x00, // movss  xmm0, [distance squared]
        0xF3, 0x0F, 0x59, 0xD2,                         // mulss  xmm2, xmm2
        0xF3, 0x0F, 0x58, 0xCA,                         // addss  xmm1, xmm2
        0x33, 0xC0,                                     // xor    eax, eax
        0x0F, 0x2F, 0xC1,                               // comiss xmm0, xmm1
        0x72, 0x04,                                     // jb     too far
    ];

    // Where the operand (4 bytes) starts in each pattern.
    public const int OperandX64 = 11, OperandX86 = 8;

    // The image offset of the client's "nameplate distance squared" number,
    // or -1 if it can't be found or doesn't hold 41 squared (so a client
    // that differs is left alone). image is the running game's main module
    // as read from memory, loaded at baseAddress.
    internal static int Find(byte[] image, IntPtr baseAddress, bool is64Bit)
    {
        var offset = Locate(image, baseAddress, is64Bit);
        return offset >= 0 && BitConverter.ToSingle(image, offset) == DefaultYards * DefaultYards ? offset : -1;
    }

    // The same without looking at the number's value.
    internal static int Locate(byte[] image, IntPtr baseAddress, bool is64Bit)
    {
        var at = NameplatePatch.FindOnce(image, is64Bit ? X64 : X86);
        if (at < 0)
            return -1;

        long offset;
        if (is64Bit)
        {
            var operand = at + OperandX64;
            offset = operand + 4 + BitConverter.ToInt32(image, operand);        // rip-relative
        }
        else
        {
            offset = BitConverter.ToUInt32(image, at + OperandX86) - baseAddress.ToInt64();   // absolute
        }

        return offset < 0 || offset + 4 > image.Length ? -1 : (int)offset;
    }

    // Sets the distance. Returns false, changing nothing, if yards is the
    // game's own 41 (or out of range) or the number isn't found.
    internal static bool Install(IntPtr hProcess, IntPtr baseAddress, byte[] image, bool is64Bit, int yards)
    {
        if (yards == DefaultYards || yards < MinYards || yards > MaxYards)
            return false;

        var offset = Find(image, baseAddress, is64Bit);
        if (offset < 0)
            return false;

        RemoteMemory.Write(hProcess, IntPtr.Add(baseAddress, offset),
            BitConverter.GetBytes((float)(yards * yards)), "the nameplate distance");
        return true;
    }
}
