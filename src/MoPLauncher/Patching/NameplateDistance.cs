namespace MoPLauncher.Patching;

// Nameplates and distance: tells add-ons how far away each nameplate's unit
// is, and can change how far away a unit still gets a nameplate.
//
// The 5.4.8 client shows a nameplate for a unit within 41 yards of the player
// (measured in 3D). An add-on is never told how far a plate's unit is, so it
// can't fade or hide the far ones, and the game has no setting for the range
// (later clients got the nameplateMaxDistance console variable).
//
// The routine that decides whether a unit gets a nameplate (0x1406D74D0 in
// Wow-64.exe, 0x0084E917 in Wow.exe) works out the squared distance between
// the unit and the player and compares it with one number in the client's
// data, 1681 (41 squared), which nothing else reads. Two things are done
// there:
//
//  1. The number can be overwritten (NameplateDistance in config.json).
//
//  2. The compare is moved into a small block of new code that first stores
//     two things in the unit's nameplate frame, in the field Frame:GetID()
//     returns (nameplates don't use their ID): the distance in whole yards
//     (at most 63) in the low 6 bits; above it, in 5 bits, how far the
//     unit is above or below the player (at most 31 yards); and above
//     that the low 20 bits of the unit's GUID, the last five hex digits of
//     what UnitGUID and the combat log give. An add-on reads
//     id = plate:GetID(): the distance is id % 64, the height difference
//     floor(id / 64) % 32, and floor(id / 2048) tells it which unit the
//     plate is, so it can show combat-log debuffs on the right plate
//     without the unit being targeted. The block ends by doing exactly what the replaced
//     instructions did.
//
// 64-bit, at 0x1406D7666 (rdi = unit, xmm1 = distance squared, xmm0 = height
// difference squared, ebx = 0):
//     comiss xmm1, [distance squared limit]
//     ja     +5
//     mov    ebx, 1
//     mov    eax, ebx
//     jmp    exit
// becomes "jmp [new code]"; see Cave64 for the new code.
//
// 32-bit, at 0x0084EA00 (esi = unit, xmm1 = dx*dx + dy*dy, xmm2 = dz):
//     movss  xmm0, [distance squared limit]
//     mulss  xmm2, xmm2
//     addss  xmm1, xmm2
//     xor    eax, eax
//     comiss xmm0, xmm1
//     jb     exit
//     jmp    shown
// becomes "jmp new code"; see Cave86.
//
//  3. The new code also lets an add-on set the range while the game runs.
//     Add-ons can't write a number the game's own code reads, except a
//     frame's ID, so the range is taken from WorldFrame's: after
//     WorldFrame:SetID(50) units get a nameplate within 50 yards. An ID
//     outside 10 to 60 (it is 0 unless an add-on sets it) means "use the
//     number from 1". WorldFrame is reached as the parent of the first
//     nameplate in the client's list of them (the list the routine that
//     picks the plate under the cursor walks; NameplatePatch.cs), so until
//     the first nameplate exists the number from 1 applies.
//
// 0x00 bytes in the patterns are wildcards. Each pattern starts a little
// before the replaced instructions and matches once in its client.
public static class NameplateDistance
{
    public const int DefaultYards = 41;
    public const int MinYards = 10;
    public const int MaxYards = 60;

    public static readonly byte[] X64 =
    [
        0xF3, 0x0F, 0x59, 0xC0,                         // mulss  xmm0, xmm0
        0xF3, 0x0F, 0x58, 0xC8,                         // addss  xmm1, xmm0
        0x0F, 0x2F, 0x0D, 0x00, 0x00, 0x00, 0x00,       // comiss xmm1, [rip+limit]   <- replaced from here
        0x77, 0x05,                                     // ja     too far
        0xBB, 0x01, 0x00, 0x00, 0x00,                   // mov    ebx, 1
        0x8B, 0xC3,                                     // mov    eax, ebx
        0xE9, 0x00, 0x00, 0x00, 0x00,                   // jmp    exit                <- to here
        0x48, 0x8B, 0x6C, 0x24, 0x70,                   // mov    rbp, [rsp+70h]
    ];

    public static readonly byte[] X86 =
    [
        0xF3, 0x0F, 0x58, 0xC8,                         // addss  xmm1, xmm0
        0xF3, 0x0F, 0x10, 0x05, 0x00, 0x00, 0x00, 0x00, // movss  xmm0, [limit]       <- replaced from here
        0xF3, 0x0F, 0x59, 0xD2,                         // mulss  xmm2, xmm2
        0xF3, 0x0F, 0x58, 0xCA,                         // addss  xmm1, xmm2
        0x33, 0xC0,                                     // xor    eax, eax
        0x0F, 0x2F, 0xC1,                               // comiss xmm0, xmm1
        0x72, 0x04,                                     // jb     exit
        0xEB, 0xA2,                                     // jmp    shown               <- to here
        0x33, 0xC0,                                     // xor    eax, eax
        0x5F, 0x5E, 0x5B,                               // pop    edi / esi / ebx
    ];

    // In each pattern: where the replaced instructions start, how many bytes
    // they are, and where the limit's operand is.
    public const int SiteX64 = 8, SiteLengthX64 = 21, OperandX64 = 11;
    public const int SiteX86 = 4, SiteLengthX86 = 25, OperandX86 = 8;

    // Where the client keeps things, from its own code: the nameplate pointer
    // in a unit (set where the plate is created), a frame's ID (read by the
    // GetID script method) and the unit's GUID in a nameplate (compared with
    // the mouseover GUID where the plate under the cursor is picked).
    public const int UnitPlateX64 = 0x2E0, FrameIdX64 = 0x150, PlateGuidX64 = 0x370;
    public const int UnitPlateX86 = 0x1F8, FrameIdX86 = 0xC4, PlateGuidX86 = 0x230;

    // A frame's parent (what the nameplate's GetParent virtual returns), and
    // how far before NameplatePatch's click site the instruction that loads
    // the first nameplate of the client's list is ("mov rbx, [rip+list]",
    // "mov ebx, [list]").
    public const int FrameParentX64 = 0xF8, FrameParentX86 = 0x98;
    public const int ListLoadX64 = 0x49, ListLoadX86 = 0x44;

    // Image offsets found in the running game's main module.
    // List is the address in the game of the pointer to the first nameplate,
    // 0 if it wasn't found (then the range can't be set from in game).
    internal readonly record struct Site(int Offset, int Limit, int Exit, int Shown, long List);

    // Finds the range check. Null if the pattern doesn't match exactly once
    // or what it points at makes no sense. image is the main module as read
    // from memory, loaded at baseAddress. Shown is only used on 32-bit.
    internal static Site? Locate(byte[] image, IntPtr baseAddress, bool is64Bit)
    {
        var at = NameplatePatch.FindOnce(image, is64Bit ? X64 : X86);
        if (at < 0)
            return null;

        long limit;
        int site, exit, shown = 0;
        if (is64Bit)
        {
            site = at + SiteX64;
            var operand = at + OperandX64;
            limit = operand + 4 + BitConverter.ToInt32(image, operand);         // rip-relative
            var jump = site + 16;                                               // the E9
            exit = jump + 5 + BitConverter.ToInt32(image, jump + 1);
        }
        else
        {
            site = at + SiteX86;
            limit = BitConverter.ToUInt32(image, at + OperandX86) - baseAddress.ToInt64();   // absolute
            exit = site + 23 + (sbyte)image[site + 22];                         // jb rel8
            shown = site + 25 + (sbyte)image[site + 24];                        // jmp rel8
        }

        if (limit < 0 || limit + 4 > image.Length || exit < 0 || exit >= image.Length || shown < 0 || shown >= image.Length)
            return null;
        return new Site(site, (int)limit, exit, shown, LocateList(image, baseAddress, is64Bit));
    }

    // The address of the client's pointer to its first nameplate, read from
    // the instruction that loads it; 0 if that instruction isn't where it
    // is in build 18414. image must have the click site as the client has it
    // on disk (not yet patched).
    internal static long LocateList(byte[] image, IntPtr baseAddress, bool is64Bit)
    {
        var click = NameplatePatch.FindOnce(image, is64Bit ? NameplatePatch.ClickSiteX64 : NameplatePatch.ClickSiteX86);
        var at = click - (is64Bit ? ListLoadX64 : ListLoadX86);
        if (click < 0 || at < 0)
            return 0;

        long list;
        if (is64Bit)
        {
            if (image[at] != 0x48 || image[at + 1] != 0x8B || image[at + 2] != 0x1D)
                return 0;
            list = at + 7 + BitConverter.ToInt32(image, at + 3);                // rip-relative
        }
        else
        {
            if (image[at] != 0x8B || image[at + 1] != 0x1D)
                return 0;
            list = BitConverter.ToUInt32(image, at + 2) - baseAddress.ToInt64(); // absolute
        }

        return list < 0 || list + 8 > image.Length ? 0 : baseAddress.ToInt64() + list;
    }

    // The new code for the 64-bit client. limit, exit and list are addresses
    // in the game; with list 0 the part that reads WorldFrame's ID is left
    // out.
    internal static byte[] Cave64(long limit, long exit, long list)
    {
        var code = new List<byte>
        {
            0x48, 0x8B, 0x87,                           // mov    rax, [rdi+UnitPlate]   the unit's nameplate
        };
        code.AddRange(BitConverter.GetBytes(UnitPlateX64));
        code.AddRange([
            0x48, 0x85, 0xC0,                           // test   rax, rax
            0x74, 0x40,                                 // jz     +64                    none yet
            0xF3, 0x0F, 0x51, 0xC0,                     // sqrtss xmm0, xmm0             height difference in yards
            0xF3, 0x0F, 0x2C, 0xD0,                     // cvttss2si edx, xmm0
            0x83, 0xFA, 0x1F,                           // cmp    edx, 31
            0x76, 0x05,                                 // jbe    +5
            0xBA, 0x1F, 0x00, 0x00, 0x00,               // mov    edx, 31
            0xC1, 0xE2, 0x06,                           // shl    edx, 6
            0xF3, 0x0F, 0x51, 0xC1,                     // sqrtss xmm0, xmm1             distance in yards
            0xF3, 0x0F, 0x2C, 0xC8,                     // cvttss2si ecx, xmm0
            0x83, 0xF9, 0x3F,                           // cmp    ecx, 63
            0x76, 0x05,                                 // jbe    +5
            0xB9, 0x3F, 0x00, 0x00, 0x00,               // mov    ecx, 63
            0x0B, 0xCA,                                 // or     ecx, edx
            0x8B, 0x90]);                               // mov    edx, [rax+PlateGuid]   low half of the unit's GUID
        code.AddRange(BitConverter.GetBytes(PlateGuidX64));
        code.AddRange([
            0xC1, 0xE2, 0x0B,                           // shl    edx, 11
            0x81, 0xE2, 0x00, 0xF8, 0xFF, 0x7F,         // and    edx, 7FFFF800h         20 bits of it, above the yards
            0x0B, 0xCA,                                 // or     ecx, edx
            0x89, 0x88]);                               // mov    [rax+FrameId], ecx
        code.AddRange(BitConverter.GetBytes(FrameIdX64));
        code.AddRange([0x48, 0xBA]);                    // mov    rdx, limit
        code.AddRange(BitConverter.GetBytes(limit));
        code.AddRange([0xF3, 0x0F, 0x10, 0x02]);        // movss  xmm0, [rdx]            the limit, squared
        if (list != 0)
        {
            code.AddRange([0x48, 0xBA]);                // mov    rdx, list
            code.AddRange(BitConverter.GetBytes(list));
            code.AddRange([
                0x48, 0x8B, 0x12,                       // mov    rdx, [rdx]             the first nameplate
                0xF6, 0xC2, 0x01,                       // test   dl, 1
                0x75, 0x28,                             // jnz    compare                the list is empty
                0x48, 0x85, 0xD2,                       // test   rdx, rdx
                0x74, 0x23,                             // jz     compare
                0x48, 0x8B, 0x92]);                     // mov    rdx, [rdx+FrameParent] WorldFrame
            code.AddRange(BitConverter.GetBytes(FrameParentX64));
            code.AddRange([
                0x48, 0x85, 0xD2,                       // test   rdx, rdx
                0x74, 0x17,                             // jz     compare
                0x8B, 0x92]);                           // mov    edx, [rdx+FrameId]     the range an add-on set
            code.AddRange(BitConverter.GetBytes(FrameIdX64));
            code.AddRange([
                0x83, 0xFA, MinYards,                   // cmp    edx, 10
                0x72, 0x0C,                             // jb     compare                not set
                0x83, 0xFA, MaxYards,                   // cmp    edx, 60
                0x77, 0x07,                             // ja     compare
                0x0F, 0xAF, 0xD2,                       // imul   edx, edx
                0xF3, 0x0F, 0x2A, 0xC2]);               // cvtsi2ss xmm0, edx
        }
        code.AddRange([
            0x0F, 0x2F, 0xC8,                           // comiss xmm1, xmm0             compare: from here on, as before
            0x77, 0x05,                                 // ja     +5
            0xBB, 0x01, 0x00, 0x00, 0x00,               // mov    ebx, 1
            0x8B, 0xC3,                                 // mov    eax, ebx
            0x48, 0xBA]);                               // mov    rdx, exit
        code.AddRange(BitConverter.GetBytes(exit));
        code.AddRange([0xFF, 0xE2]);                    // jmp    rdx
        return [.. code];
    }

    // The new code for the 32-bit client, to be placed at address cave.
    // limitOperand is the limit's address as the client's own instruction
    // has it; exit, shown and list are addresses in the game; with list 0
    // the part that reads WorldFrame's ID is left out.
    internal static byte[] Cave86(uint cave, uint limitOperand, uint exit, uint shown, uint list)
    {
        var code = new List<byte>
        {
            0xF3, 0x0F, 0x59, 0xD2,                     // mulss  xmm2, xmm2
            0xF3, 0x0F, 0x58, 0xCA,                     // addss  xmm1, xmm2             distance squared
            0x8B, 0x86,                                 // mov    eax, [esi+UnitPlate]   the unit's nameplate
        };
        code.AddRange(BitConverter.GetBytes(UnitPlateX86));
        code.AddRange([
            0x85, 0xC0,                                 // test   eax, eax
            0x74, 0x40,                                 // jz     +64                    none yet
            0xF3, 0x0F, 0x51, 0xC2,                     // sqrtss xmm0, xmm2             height difference in yards
            0xF3, 0x0F, 0x2C, 0xD0,                     // cvttss2si edx, xmm0
            0x83, 0xFA, 0x1F,                           // cmp    edx, 31
            0x76, 0x05,                                 // jbe    +5
            0xBA, 0x1F, 0x00, 0x00, 0x00,               // mov    edx, 31
            0xC1, 0xE2, 0x06,                           // shl    edx, 6
            0xF3, 0x0F, 0x51, 0xC1,                     // sqrtss xmm0, xmm1             distance in yards
            0xF3, 0x0F, 0x2C, 0xC8,                     // cvttss2si ecx, xmm0
            0x83, 0xF9, 0x3F,                           // cmp    ecx, 63
            0x76, 0x05,                                 // jbe    +5
            0xB9, 0x3F, 0x00, 0x00, 0x00,               // mov    ecx, 63
            0x0B, 0xCA,                                 // or     ecx, edx
            0x8B, 0x90]);                               // mov    edx, [eax+PlateGuid]   low half of the unit's GUID
        code.AddRange(BitConverter.GetBytes(PlateGuidX86));
        code.AddRange([
            0xC1, 0xE2, 0x0B,                           // shl    edx, 11
            0x81, 0xE2, 0x00, 0xF8, 0xFF, 0x7F,         // and    edx, 7FFFF800h         20 bits of it, above the yards
            0x0B, 0xCA,                                 // or     ecx, edx
            0x89, 0x88]);                               // mov    [eax+FrameId], ecx
        code.AddRange(BitConverter.GetBytes(FrameIdX86));
        code.AddRange([0xF3, 0x0F, 0x10, 0x05]);        // movss  xmm0, [limit]          the limit, squared
        code.AddRange(BitConverter.GetBytes(limitOperand));
        if (list != 0)
        {
            code.AddRange([0x8B, 0x15]);                // mov    edx, [list]            the first nameplate
            code.AddRange(BitConverter.GetBytes(list));
            code.AddRange([
                0xF6, 0xC2, 0x01,                       // test   dl, 1
                0x75, 0x25,                             // jnz    compare                the list is empty
                0x85, 0xD2,                             // test   edx, edx
                0x74, 0x21,                             // jz     compare
                0x8B, 0x92]);                           // mov    edx, [edx+FrameParent] WorldFrame
            code.AddRange(BitConverter.GetBytes(FrameParentX86));
            code.AddRange([
                0x85, 0xD2,                             // test   edx, edx
                0x74, 0x17,                             // jz     compare
                0x8B, 0x92]);                           // mov    edx, [edx+FrameId]     the range an add-on set
            code.AddRange(BitConverter.GetBytes(FrameIdX86));
            code.AddRange([
                0x83, 0xFA, MinYards,                   // cmp    edx, 10
                0x72, 0x0C,                             // jb     compare                not set
                0x83, 0xFA, MaxYards,                   // cmp    edx, 60
                0x77, 0x07,                             // ja     compare
                0x0F, 0xAF, 0xD2,                       // imul   edx, edx
                0xF3, 0x0F, 0x2A, 0xC2]);               // cvtsi2ss xmm0, edx
        }
        code.AddRange([
            0x33, 0xC0,                                 // xor    eax, eax               compare: from here on, as before
            0x0F, 0x2F, 0xC1,                           // comiss xmm0, xmm1
            0x72, 0x05,                                 // jb     +5
            0xE9]);                                     // jmp    shown
        code.AddRange(BitConverter.GetBytes(shown - (cave + (uint)code.Count + 4)));
        code.Add(0xE9);                                 // jmp    exit
        code.AddRange(BitConverter.GetBytes(exit - (cave + (uint)code.Count + 4)));
        return [.. code];
    }

    // The bytes that replace the range check: a jump to the new code, padded
    // with breakpoints nothing reaches.
    internal static byte[] Jump(long site, long cave, bool is64Bit)
    {
        var code = new byte[is64Bit ? SiteLengthX64 : SiteLengthX86];
        Array.Fill(code, (byte)0xCC);
        if (is64Bit)
        {
            new byte[] { 0xFF, 0x25, 0x00, 0x00, 0x00, 0x00 }.CopyTo(code, 0);  // jmp [rip+0]
            BitConverter.GetBytes(cave).CopyTo(code, 6);
        }
        else
        {
            code[0] = 0xE9;                                                     // jmp rel32
            BitConverter.GetBytes((uint)(cave - (site + 5))).CopyTo(code, 1);
        }
        return code;
    }

    // Sets the range when yards isn't the game's own 41, and makes the game
    // store each plate's distance. Returns false, changing nothing, if the
    // range check isn't found or its limit isn't 41 squared (a client that
    // differs is left alone).
    internal static bool Install(IntPtr hProcess, IntPtr baseAddress, byte[] image, bool is64Bit, int yards)
    {
        if (Locate(image, baseAddress, is64Bit) is not { } found
            || BitConverter.ToSingle(image, found.Limit) != DefaultYards * DefaultYards)
            return false;

        if (yards != DefaultYards && yards >= MinYards && yards <= MaxYards)
        {
            RemoteMemory.Write(hProcess, IntPtr.Add(baseAddress, found.Limit),
                BitConverter.GetBytes((float)(yards * yards)), "the nameplate distance");
        }

        var start = baseAddress.ToInt64();
        var block = RemoteMemory.AllocateExecutable(hProcess, 256, "the nameplate distance code");
        var cave = is64Bit
            ? Cave64(start + found.Limit, start + found.Exit, found.List)
            : Cave86((uint)block.ToInt64(), BitConverter.ToUInt32(image, found.Offset + 4),
                (uint)(start + found.Exit), (uint)(start + found.Shown), (uint)found.List);
        RemoteMemory.WriteCode(hProcess, block, cave, "the nameplate distance code");
        RemoteMemory.WriteCode(hProcess, IntPtr.Add(baseAddress, found.Offset),
            Jump(start + found.Offset, block.ToInt64(), is64Bit), "the nameplate range check");
        return true;
    }
}
