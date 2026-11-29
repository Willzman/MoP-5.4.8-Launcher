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

    // The second half. The client decides which nameplate is under the cursor
    // (and so which one a click targets) by testing the cursor against each
    // plate's own rectangle, not against the frame's click area, so
    // SetHitRectInsets on a nameplate has no effect on clicks. Every frame
    // already keeps its click area (rectangle plus insets) up to date, and the
    // client has a routine that tests a point against it, the one ordinary
    // frames use. This patch points the nameplate test at that routine: with
    // no insets set the result is the same as before, and an add-on that
    // moves a plate's insets moves where the plate is clicked.
    //
    // In the "which plate is under the cursor" routine (0x140928010 in
    // Wow-64.exe, 0x0099740F in Wow.exe) the test is
    //     lea  rcx, [plate+38h]   ; the plate's layout part
    //     mov  rdx, point
    //     call RectContains       ; 0x1400C8DC0
    // and becomes
    //     mov  rcx, plate
    //     mov  rdx, point
    //     call FrameHitTest       ; 0x1400A8240 (0x00468B26 in Wow.exe)
    // Both routines take the same arguments and return the same way.
    public static readonly byte[] ClickSiteX64 =
    [
        0x48, 0x8D, 0x4B, 0x38,                         // lea   rcx, [rbx+38h]       <- replaced
        0x48, 0x8B, 0xD5,                               // mov   rdx, rbp
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  RectContains         <- retargeted
        0x85, 0xC0,                                     // test  eax, eax
        0x74, 0x51,                                     // jz    next plate
        0x48, 0x85, 0xFF,                               // test  rdi, rdi
        0x74, 0x49,                                     // jz    ...
        0x8B, 0x83, 0xF8, 0x03, 0x00, 0x00,             // mov   eax, [rbx+3F8h]
        0x89, 0x44, 0x24, 0x20,                         // mov   [rsp+20h], eax
    ];

    public static readonly byte[] ClickSiteX64Patched = [0x48, 0x8B, 0xCB, 0x90];   // mov rcx, rbx; nop

    public static readonly byte[] HitTestX64 =
    [
        0x48, 0x83, 0xEC, 0x18,                         // sub   rsp, 18h
        0xF6, 0x81, 0xC0, 0x00, 0x00, 0x00, 0x01,       // test  byte [rcx+0C0h], 1
        0x4C, 0x8B, 0xC1,                               // mov   r8, rcx
        0x75, 0x07,                                     // jnz   ...
        0x33, 0xC0,                                     // xor   eax, eax
        0x48, 0x83, 0xC4, 0x18,                         // add   rsp, 18h
        0xC3,                                           // ret
        0xF7, 0x81, 0x54, 0x01, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, // test dword [rcx+154h], 2000h
        0x0F, 0x84,                                     // jz    ...
    ];

    public static readonly byte[] ClickSiteX86 =
    [
        0xFF, 0x75, 0x08,                               // push  [ebp+8]
        0x8D, 0x4B, 0x20,                               // lea   ecx, [ebx+20h]       <- replaced
        0xE8, 0x00, 0x00, 0x00, 0x00,                   // call  RectContains         <- retargeted
        0x85, 0xC0,                                     // test  eax, eax
        0x74, 0x2D,                                     // jz    next plate
        0x85, 0xF6,                                     // test  esi, esi
        0x74, 0x26,                                     // jz    ...
        0x8D, 0xB3, 0x78, 0x02, 0x00, 0x00,             // lea   esi, [ebx+278h]
        0x8D, 0x7D, 0xE0,                               // lea   edi, [ebp-20h]
        0xA5, 0xA5, 0xA5,                               // movsd x3
    ];

    public static readonly byte[] ClickSiteX86Patched = [0x8B, 0xCB, 0x90];         // mov ecx, ebx; nop

    public static readonly byte[] HitTestX86 =
    [
        0x55,                                           // push  ebp
        0x8B, 0xEC,                                     // mov   ebp, esp
        0x83, 0xEC, 0x20,                               // sub   esp, 20h
        0xF6, 0x41, 0x64, 0x01,                         // test  byte [ecx+64h], 1
        0x75, 0x07,                                     // jnz   ...
        0x33, 0xC0,                                     // xor   eax, eax
        0xE9, 0xB7, 0x00, 0x00, 0x00,                   // jmp   return
        0xBA, 0x00, 0x20, 0x00, 0x00,                   // mov   edx, 2000h
        0x85, 0x91, 0xC8, 0x00, 0x00, 0x00,             // test  [ecx+0C8h], edx
        0x74, 0x68,                                     // jz    ...
    ];

    // Where in each click-site pattern the replaced instruction and the call start.
    public const int ClickLeaX64 = 0, ClickCallX64 = 7, ClickLeaX86 = 3, ClickCallX86 = 6;

    // Applies both halves, or neither: returns false, changing nothing, unless
    // each of the three patterns is found exactly once.
    internal static bool Install(IntPtr hProcess, IntPtr baseAddress, byte[] image, bool is64Bit)
    {
        var offset = FindOnce(image, is64Bit ? X64 : X86);
        var site = FindOnce(image, is64Bit ? ClickSiteX64 : ClickSiteX86);
        var hitTest = FindOnce(image, is64Bit ? HitTestX64 : HitTestX86);
        if (offset < 0 || site < 0 || hitTest < 0)
            return false;

        var nops = new byte[CallLength];
        Array.Fill(nops, (byte)0x90);
        RemoteMemory.WriteCode(hProcess, IntPtr.Add(baseAddress, offset), nops, "the nameplate setup");

        var (lea, code) = ClickCode(image, site, hitTest, is64Bit);
        RemoteMemory.WriteCode(hProcess, IntPtr.Add(baseAddress, lea), code, "the nameplate click test");
        return true;
    }

    // The bytes that replace the click test, and the image offset they go at:
    // "load the plate itself" and the call, retargeted at the frame hit test.
    internal static (int Offset, byte[] Code) ClickCode(byte[] image, int site, int hitTest, bool is64Bit)
    {
        var lea = site + (is64Bit ? ClickLeaX64 : ClickLeaX86);
        var call = site + (is64Bit ? ClickCallX64 : ClickCallX86);
        var code = new byte[call + CallLength - lea];
        Array.Copy(image, lea, code, 0, code.Length);
        (is64Bit ? ClickSiteX64Patched : ClickSiteX86Patched).CopyTo(code, 0);
        BitConverter.GetBytes(hitTest - (call + CallLength)).CopyTo(code, call - lea + 1);
        return (lea, code);
    }

    // The offset of the pattern's only match, or -1 if there are none or several.
    internal static int FindOnce(byte[] image, byte[] pattern)
    {
        var offset = ClientLauncher.IndexOfWildcard(image, pattern, 0);
        return offset < 0 || ClientLauncher.IndexOfWildcard(image, pattern, offset + 1) >= 0 ? -1 : offset;
    }
}
