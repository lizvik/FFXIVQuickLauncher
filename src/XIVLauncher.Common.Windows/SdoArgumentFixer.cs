// Adapted from ottercorp/FfxivArgLauncher at e2e3212.
/*
MIT License

Copyright (c) 2025 Odder Otter Interactive

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

*/
namespace XIVLauncher.Common.Windows;

using Iced.Intel;
using Reloaded.Memory.Buffers;
using Reloaded.Memory.Sigscan;
using Reloaded.Memory.Sources;

using Serilog;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static Iced.Intel.AssemblerRegisters;
using Decoder = Iced.Intel.Decoder;

public unsafe sealed class SdoArgumentFixer
{
    private readonly Process targetProcess;
    private readonly ExternalMemory extMemory;
    private readonly PrivateMemoryBuffer memoryBuffer;
    private readonly Scanner scanner;
    private nint mainModuleRegionSize;

    private nuint mainModuleBaseAddress;

    private nuint argFixFunctionAddr;

    public SdoArgumentFixer(Process targetProcess)
    {
        this.targetProcess = targetProcess;
#if DEBUG
        Log.Information($"TargetProcess: {targetProcess.Id}");
#endif

        this.extMemory = new ExternalMemory(targetProcess);
        this.memoryBuffer = new MemoryBufferHelper(targetProcess).CreatePrivateMemoryBuffer(0x4000);
        this.GetMainModuleAddress();
        this.extMemory.ReadRaw(this.mainModuleBaseAddress, out var exeData, (int)this.mainModuleRegionSize);
        this.scanner = new Scanner(exeData);
    }

    public void Fix()
    {
        this.SetupArgFixFunction();
        var sig = "E8 ?? ?? ?? ?? 44 38 64 24";
        var addr = this.scanner.FindPattern(sig);
        if (!addr.Found)
        {
            throw new Exception($"Can not find address for sdologin:{sig}");
        }

        var callAddr = this.mainModuleBaseAddress + (nuint)addr.Offset;
        this.extMemory.Read<int>(callAddr + 1, out var funcOffset);
        var funcAddr = callAddr + (nuint)funcOffset + 5;
        Log.Verbose($"Found sdoLogin Address:{funcAddr:X} ({callAddr:X} + {funcOffset:X} + 5)");
        this.SetupHook(funcAddr);
    }

    private static byte[] Assemble(Assembler assembler, ulong rip = 0)
    {
        using var stream = new MemoryStream();
        assembler.Assemble(new StreamCodeWriter(stream), rip);

        stream.Position = 0;
        var reader = new StreamCodeReader(stream);

        int next;
        var bytes = new byte[stream.Length];
        while ((next = reader.ReadByte()) >= 0)
        {
            bytes[stream.Position - 1] = (byte)next;
        }

        return bytes;
    }

    public void SetupArgFixFunction()
    {
        var strTestId = "DEV.TestSID=";
        var strSndaId = "XL.SndaId=";

        var strTestIdAddress = this.memoryBuffer.Add(Encoding.ASCII.GetBytes(strTestId + '\0'));
        var strSndaIdAddress = this.memoryBuffer.Add(Encoding.ASCII.GetBytes(strSndaId + '\0'));

        var asm = new Assembler(64);
        var exit = asm.CreateLabel();
        var testId = asm.CreateLabel();
        var sndaId = asm.CreateLabel();
        var loop = asm.CreateLabel();
        var incr = asm.CreateLabel();

        var strncmp = asm.CreateLabel();


        asm.mov(__[rsp + 0x08], rbx);
        asm.mov(__[rsp + 0x10], rbp);
        asm.mov(__[rsp + 0x18], rsi);
        asm.mov(__[rsp + 0x20], rdi);
        asm.push(r14);
        asm.sub(rsp, 0x20);

        asm.xor(r14, r14);
        asm.mov(__qword_ptr[rcx + 0x61], 1);

        asm.mov(rdi, rcx);
        asm.mov(rbx, __[rcx + 8]);
        asm.mov(ebp, r14d);
        asm.mov(esi, r14d);
        asm.cmp(__[rcx], r14d);
        asm.jle(exit);

        asm.Label(ref testId);
        asm.mov(rcx, __[rbx]);
        asm.lea(rdx, __[strTestIdAddress]);
        asm.mov(r8d, strTestId.Length);
        asm.call(strncmp);
        asm.test(eax, eax);
        asm.jnz(sndaId);
        asm.mov(rax, __[rbx]);
        asm.mov(r14d, 1);
        asm.add(rax, strTestId.Length);
        asm.mov(__[rdi + 0xA0], rax);
        asm.jmp(loop);

        asm.Label(ref sndaId);
        asm.mov(rcx, __[rbx]);
        asm.lea(rdx, __qword_ptr[strSndaIdAddress]);
        asm.mov(r8d, strSndaId.Length);
        asm.call(strncmp);
        asm.test(eax, eax);
        asm.jnz(loop);
        asm.mov(rax, __[rbx]);
        asm.mov(ebp, 1);
        asm.add(rax, strSndaId.Length);
        asm.mov(__[rdi + 0xA8], rax);

        asm.Label(ref loop);
        asm.inc(esi);
        asm.add(rbx, 8);
        asm.cmp(esi, __[rdi]);
        asm.jl(testId);

        asm.Label(ref exit);
        asm.mov(rbx, __[rsp + 0x28 + 0x08]);
        asm.xor(eax, 218105633);
        asm.mov(rsi, __[rsp + 0x28 + 0x18]);
        asm.cdq();
        asm.mov(rdi, __[rsp + 0x28 + 0x20]);
        asm.imul(ebp, r14d);
        asm.idiv(ebp);
        asm.mov(rbp, __[rsp + 0x28 + 0x10]);
        asm.add(rsp, 0x20);
        asm.pop(r14);
        asm.ret();






        var return_0 = asm.CreateLabel();
        var return_value = asm.CreateLabel();

        asm.Label(ref strncmp);
        asm.test(r8, r8);
        asm.jz(return_0);
        asm.sub(rcx, rdx);

        asm.AnonymousLabel();
        asm.movzx(eax, __byte_ptr[rcx + rdx]);
        asm.dec(r8);
        asm.movzx(r9d, __byte_ptr[rdx]);
        asm.lea(rdx, __[rdx + 1]);
        asm.cmp(al, r9b);
        asm.jnz(return_value);
        asm.test(al, al);
        asm.jz(return_0);
        asm.test(r8, r8);
        asm.jnz(asm.@B);

        asm.Label(ref return_0);
        asm.xor(eax, eax);
        asm.ret();

        asm.Label(ref return_value);
        asm.sub(eax, r9d);
        asm.ret();

        var bytes = Assemble(asm);
        this.argFixFunctionAddr = this.memoryBuffer.Add(bytes);
        Log.Information($"ArgFixFunctionAddress: 0x{this.argFixFunctionAddr:X}");

        if (this.argFixFunctionAddr == 0)
        {
            throw new Exception("Unable to allocate ArgFixFunction");
        }

        this.extMemory.ChangePermission(this.argFixFunctionAddr, bytes.Length, Reloaded.Memory.Kernel32.Kernel32.MEM_PROTECTION.PAGE_EXECUTE_READWRITE);
    }


    public void SetupHook(nuint sdoLoginAddr)
    {
        this.extMemory.ReadRaw(sdoLoginAddr, out var original, 64);
        this.extMemory.WriteRaw(sdoLoginAddr, BuildHook(original, sdoLoginAddr, this.argFixFunctionAddr));
    }

    internal static byte[] BuildHook(byte[] original, ulong sourceAddress, ulong targetAddress)
    {
        var asm = new Assembler(64);
        asm.mov(rax, targetAddress);
        asm.jmp(rax);
        var jumpLength = Assemble(asm).Length;
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(original));
        decoder.IP = sourceAddress;
        while (decoder.IP - sourceAddress < (ulong)jumpLength)
        {
            var instruction = decoder.Decode();
            if (instruction.Code == Code.INVALID)
                throw new InvalidOperationException("Unable to decode the CN login entry point.");
        }
        var replacedLength = checked((int)(decoder.IP - sourceAddress));
        for (var i = jumpLength; i < replacedLength; i++) asm.nop();
        return Assemble(asm);
    }

    private void GetMainModuleAddress()
    {
        this.mainModuleRegionSize = 0;
        for (var mbi = new MEMORY_BASIC_INFORMATION { };
            VirtualQueryEx(this.targetProcess.Handle, mbi.BaseAddress, out mbi, Marshal.SizeOf<MEMORY_BASIC_INFORMATION>());
            mbi.BaseAddress = mbi.BaseAddress + mbi.RegionSize)
        {
            var lpFilename = new StringBuilder(1024);
            int result = GetMappedFileNameW(this.targetProcess.Handle, mbi.BaseAddress, lpFilename, lpFilename.Capacity);
            if (result > 0)
            {
                string fileName = lpFilename.ToString();
                Log.Verbose($"Mapped File: {fileName}, Base Address: {mbi.BaseAddress:X}, AllocationBase Address: {mbi.AllocationBase:X},Size: {mbi.RegionSize}");
                if (Path.GetFileName(fileName) == "ffxiv_dx11.exe")
                {
                    this.mainModuleBaseAddress = (nuint)mbi.AllocationBase;
                    this.mainModuleRegionSize += mbi.RegionSize;
                }
            }
        }

        if (this.mainModuleBaseAddress == 0)
        {
            throw new Exception("Can not found main module");
        }

        Log.Verbose($"AllocationBase Address: {this.mainModuleBaseAddress:X},Size: {this.mainModuleRegionSize}");
    }


    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("psapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetMappedFileNameW(IntPtr hProcess, IntPtr lpv, StringBuilder lpFilename, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, int dwLength);
}
