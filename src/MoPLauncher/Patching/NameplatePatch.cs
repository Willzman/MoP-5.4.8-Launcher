using System.ComponentModel;

namespace MoPLauncher.Patching;

// Lets add-ons move a nameplate's clickable area while the player is in
// combat, so a nameplate add-on that stacks plates neatly can keep every
// plate clickable where it draws it (retail clients got this with their
// reworked nameplates; 5.4.8 has no other way).
//
// In 5.4.8 the client marks each nameplate frame as protected when it builds
// it, and an add-on can't change a protected frame during combat. The
// nameplate constructor does this with one call to the client's "mark this
// frame protected" routine (the routine the UI XML loader runs for
// protected="true"). This patch replaces that one call with no-ops, so
// nameplates are built as ordinary frames. The combat check itself and every
// other protected frame (action buttons, unit frames) are untouched.
//
// Found by disassembling the 18414 client: Frame:SetHitRectInsets asks a
// shared "may this frame be changed now" routine, which looks at a flag that
// only three places set, one of them the nameplate constructor, just before
// it names the frame "NamePlate%d". The call is at 0x14092A5FC in Wow-64.exe
// and 0x009989A9 in Wow.exe.
//
// Each pattern starts at the call and runs on through the instructions after
// it; it matches exactly once in its client. 0x00 bytes are wildcards (call
// targets and addresses).
public static class NameplatePatch
{
    public static readonly byte[] X64 =
    [
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  MarkProtected        <- replaced
        0x8D, 0x57, 0x01,                               // lea   edx, [rdi+1]
        0x48, 0x8B, 0xCB,                               // mov   rcx, rbx
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  ...
        0x44, 0x8B, 0x0D, 0x00, 0x00, 0x00, 0x00,       // mov   r9d, [nameplate counter]
        0x4C, 0x8D, 0x05, 0x00, 0x00, 0x00, 0x00,       // lea   r8, "NamePlate%d"
        0x41, 0xFF, 0xC1,                               // inc   r9d
    ];

    public static readonly byte[] X86 =
    [
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  MarkProtected        <- replaced
        0x6A, 0x01,                                     // push  1
        0x8B, 0xCE,                                     // mov   ecx, esi
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  ...
        0xFF, 0x05, 0x00, 0x00, 0x00, 0x00,             // inc   [nameplate counter]
        0xFF, 0x35, 0x00, 0x00, 0x00, 0x00,             // push  [nameplate counter]
        0x8D, 0x45, 0xC0,                               // lea   eax, [ebp-40h]
        0x68, 0x00, 0x00, 0x00, 0x00,                   // push  "NamePlate%d"
        0x6A, 0x20,                                     // push  20h
    ];

    public const int CallLength = 5;

    // Returns false, changing nothing, if the call isn't found exactly once.
    internal static bool Install(IntPtr hProcess, IntPtr baseAddress, byte[] image, bool is64Bit)
    {
        var pattern = is64Bit ? X64 : X86;
        var offset = ClientLauncher.IndexOfWildcard(image, pattern, 0);
        if (offset < 0 || ClientLauncher.IndexOfWildcard(image, pattern, offset + 1) >= 0)
            return false;

        var nops = new byte[CallLength];
        Array.Fill(nops, (byte)0x90);
        RemoteMemory.WriteCode(hProcess, IntPtr.Add(baseAddress, offset), nops, "the nameplate setup");
        return true;
    }
}
