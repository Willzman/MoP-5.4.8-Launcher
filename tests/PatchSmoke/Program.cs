// Checks the nameplate patch against a real client.
//
//   dotnet run --project tests/PatchSmoke -- "C:\path\to\Wow-64.exe"
//
// Starts that client the way the launcher does (pointed at 127.0.0.1, so it
// reaches nothing), reads the running game's code back and checks that the
// call the patch removes is gone and that nothing around it changed. The game
// window appears for a moment and is closed again. Works for Wow.exe too.

using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using MoPLauncher.Patching;

const int TestYards = 25;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("usage: PatchSmoke <path to Wow.exe or Wow-64.exe>");
    return 2;
}

var exe = Path.GetFullPath(args[0]);
var file = File.ReadAllBytes(exe);
var is64 = PeImportTable.IsPe64Bit(file);
var pattern = is64 ? NameplatePatch.X64 : NameplatePatch.X86;

var inFile = ClientLauncher.IndexOfWildcard(file, pattern, 0);
if (inFile < 0 || ClientLauncher.IndexOfWildcard(file, pattern, inFile + 1) >= 0)
{
    Console.Error.WriteLine("FAIL: the pattern should match the exe file exactly once.");
    return 1;
}

var pid = ClientLauncher.Launch(exe, Path.GetDirectoryName(exe)!, IPAddress.Loopback, 3724, false, false, TestYards);
try
{
    var (baseAddress, size) = MainModule(pid, Path.GetFileName(exe));
    var handle = Native.OpenProcess(Native.PROCESS_VM_READ, false, pid);
    var image = new byte[size];
    var read = Native.ReadProcessMemory(handle, baseAddress, image, image.Length, out _);
    Native.CloseHandle(handle);
    if (!read)
    {
        Console.Error.WriteLine("FAIL: could not read the game's memory.");
        return 1;
    }

    // The same pattern with the call turned into five no-ops.
    var patched = (byte[])pattern.Clone();
    for (var i = 0; i < NameplatePatch.CallLength; i++)
        patched[i] = 0x90;

    var original = ClientLauncher.IndexOfWildcard(image, pattern, 0);
    var at = ClientLauncher.IndexOfWildcard(image, patched, 0);
    if (at < 0 || ClientLauncher.IndexOfWildcard(image, patched, at + 1) >= 0)
    {
        Console.Error.WriteLine("FAIL: the patched code was not found exactly once in the running game.");
        return 1;
    }

    // 0x90 is not a wildcard, so the unpatched pattern can only still match
    // at the patched spot if the call's first byte were 0x90, which it isn't.
    if (original >= 0)
    {
        Console.Error.WriteLine("FAIL: the original call is still in the running game.");
        return 1;
    }

    Console.WriteLine($"PASS: {(is64 ? "64" : "32")}-bit client, call removed at image offset 0x{at:X} " +
        $"(address 0x{baseAddress.ToInt64() + at:X}); bytes there now {Convert.ToHexString(image, at, 8)}.");

    // The click test: the plate's rectangle test is gone, and in its place is
    // "load the plate" and a call that lands on the frame hit test.
    var sitePattern = is64 ? NameplatePatch.ClickSiteX64 : NameplatePatch.ClickSiteX86;
    var leaAt = is64 ? NameplatePatch.ClickLeaX64 : NameplatePatch.ClickLeaX86;
    var callAt = is64 ? NameplatePatch.ClickCallX64 : NameplatePatch.ClickCallX86;
    var patchedSite = (byte[])sitePattern.Clone();
    (is64 ? NameplatePatch.ClickSiteX64Patched : NameplatePatch.ClickSiteX86Patched).CopyTo(patchedSite, leaAt);

    var site = NameplatePatch.FindOnce(image, patchedSite);
    var hitTest = NameplatePatch.FindOnce(image, is64 ? NameplatePatch.HitTestX64 : NameplatePatch.HitTestX86);
    if (site < 0 || hitTest < 0 || ClientLauncher.IndexOfWildcard(image, sitePattern, 0) >= 0)
    {
        Console.Error.WriteLine($"FAIL: click test not patched (site {site}, hit test {hitTest}).");
        return 1;
    }

    var target = site + callAt + NameplatePatch.CallLength + BitConverter.ToInt32(image, site + callAt + 1);
    if (target != hitTest)
    {
        Console.Error.WriteLine($"FAIL: the click test calls image offset 0x{target:X}, not the frame hit test at 0x{hitTest:X}.");
        return 1;
    }

    Console.WriteLine($"PASS: click test at image offset 0x{site + leaAt:X} now calls the frame hit test at 0x{hitTest:X}; " +
        $"bytes there now {Convert.ToHexString(image, site, callAt + NameplatePatch.CallLength)}.");

    // The nameplate distance. The range check is now a jump to new code;
    // that code must be what the launcher builds for the limit and exits it
    // names, they must lie in the game, and the limit must hold 25 squared.
    var rangePattern = (byte[])(is64 ? NameplateDistance.X64 : NameplateDistance.X86).Clone();
    var rangeSite = is64 ? NameplateDistance.SiteX64 : NameplateDistance.SiteX86;
    NameplateDistance.Jump(0, 0, is64).CopyTo(rangePattern, rangeSite);
    if (!is64)
        Array.Clear(rangePattern, rangeSite + 1, 4);            // the jump's distance: any
    var rangeAt = NameplatePatch.FindOnce(image, rangePattern);
    if (rangeAt < 0)
    {
        Console.Error.WriteLine("FAIL: the range check was not replaced by a jump.");
        return 1;
    }

    var start = baseAddress.ToInt64();
    var jumpAt = rangeAt + rangeSite;
    var caveAddress = is64
        ? BitConverter.ToInt64(image, jumpAt + 6)
        : (uint)(start + jumpAt + 5 + BitConverter.ToInt32(image, jumpAt + 1));
    var cave = new byte[256];
    handle = Native.OpenProcess(Native.PROCESS_VM_READ, false, pid);
    read = Native.ReadProcessMemory(handle, new IntPtr(caveAddress), cave, cave.Length, out _);
    Native.CloseHandle(handle);
    if (!read)
    {
        Console.Error.WriteLine($"FAIL: could not read the new code at 0x{caveAddress:X}.");
        return 1;
    }

    // The pointer to the first nameplate must be the one the routine that
    // picks the plate under the cursor loads. That is found from the click
    // site as it is on disk, so its original bytes go back into a copy.
    var unpatched = (byte[])image.Clone();
    Array.Copy(sitePattern, leaAt, unpatched, site + leaAt, callAt - leaAt);
    var listAddress = NameplateDistance.LocateList(unpatched, baseAddress, is64);

    long limitAddress, exitAddress, shownAddress = start;
    byte[] expected;
    if (is64)
    {
        limitAddress = BitConverter.ToInt64(cave, 78);
        exitAddress = BitConverter.ToInt64(cave, 162);
        expected = NameplateDistance.Cave64(limitAddress, exitAddress, listAddress);
    }
    else
    {
        var limitOperand = BitConverter.ToUInt32(cave, 86);
        limitAddress = limitOperand;
        shownAddress = (uint)(caveAddress + 150 + BitConverter.ToInt32(cave, 146));
        exitAddress = (uint)(caveAddress + 155 + BitConverter.ToInt32(cave, 151));
        expected = NameplateDistance.Cave86((uint)caveAddress, limitOperand, (uint)exitAddress, (uint)shownAddress, (uint)listAddress);
    }

    bool InGame(long address) => address >= start && address < start + image.Length - 4;
    if (!cave.AsSpan(0, expected.Length).SequenceEqual(expected)
        || !InGame(limitAddress) || !InGame(exitAddress) || !InGame(shownAddress) || !InGame(listAddress))
    {
        Console.Error.WriteLine($"FAIL: the new code at 0x{caveAddress:X} is not as built: {Convert.ToHexString(cave, 0, 180)}.");
        return 1;
    }

    var squared = BitConverter.ToSingle(image, (int)(limitAddress - start));
    if (squared != TestYards * TestYards)
    {
        Console.Error.WriteLine($"FAIL: nameplate distance squared is {squared}, not {TestYards * TestYards}.");
        return 1;
    }

    Console.WriteLine($"PASS: range check at image offset 0x{jumpAt:X} jumps to new code at 0x{caveAddress:X}; " +
        $"limit at image offset 0x{limitAddress - start:X} holds {squared} ({TestYards} yards squared); " +
        $"exit 0x{exitAddress - start:X}, shown 0x{shownAddress - start:X}, plate list 0x{listAddress - start:X}; code {Convert.ToHexString(cave, 0, expected.Length)}.");
    return 0;
}
finally
{
    try { Process.GetProcessById(pid).Kill(); } catch { }
}

static (IntPtr Base, int Size) MainModule(int pid, string name)
{
    for (var attempt = 0; attempt < 100; attempt++)
    {
        if (attempt > 0) Thread.Sleep(50);
        var snapshot = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPMODULE | Native.TH32CS_SNAPMODULE32, (uint)pid);
        if (snapshot == Native.InvalidHandleValue) continue;
        try
        {
            var entry = new Native.MODULEENTRY32 { dwSize = (uint)Marshal.SizeOf<Native.MODULEENTRY32>() };
            if (!Native.Module32First(snapshot, ref entry)) continue;
            do
            {
                if (string.Equals(entry.szModule, name, StringComparison.OrdinalIgnoreCase))
                    return (entry.modBaseAddr, (int)entry.modBaseSize);
            }
            while (Native.Module32Next(snapshot, ref entry));
        }
        finally
        {
            Native.CloseHandle(snapshot);
        }
    }
    throw new InvalidOperationException("The game's modules never became readable.");
}
