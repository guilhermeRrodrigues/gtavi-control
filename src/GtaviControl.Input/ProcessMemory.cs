using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GtaviControl.Core;
using static GtaviControl.Input.Native;

namespace GtaviControl.Input;

/// <summary>Acesso SOMENTE LEITURA à memória de outro processo (ReadProcessMemory/VirtualQueryEx).</summary>
public sealed unsafe class ProcessMemory : IMemorySource, IDisposable
{
    private IntPtr _handle;
    private readonly ulong _moduleEnd;

    public int ProcessId { get; }
    public string ProcessName { get; }
    public ulong StaticBase { get; }
    public string StaticModule { get; }
    /// <summary>Início do processo (UTC, ticks) — identifica a execução para endereços temporários.</summary>
    public long StartUtcTicks { get; }

    private ProcessMemory(IntPtr handle, int pid, string name, ulong moduleBase, ulong moduleSize, string module, long startTicks)
    {
        _handle = handle;
        ProcessId = pid;
        ProcessName = name;
        StaticBase = moduleBase;
        _moduleEnd = moduleBase + moduleSize;
        StaticModule = module;
        StartUtcTicks = startTicks;
    }

    /// <summary>Abre o processo para leitura. Lança InvalidOperationException com mensagem amigável.</summary>
    public static ProcessMemory Open(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 5)
                throw new InvalidOperationException(
                    "Acesso negado à memória do jogo. Ele provavelmente roda como administrador (ou é protegido por anti-cheat): " +
                    "feche o GtaviControl e abra com \"Executar como administrador\".");
            throw new InvalidOperationException($"Não foi possível abrir o processo {pid}: {new Win32Exception(err).Message}");
        }

        string name = "", module = "";
        ulong modBase = 0, modSize = 0;
        long start = 0;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName + ".exe";
            try { start = p.StartTime.ToUniversalTime().Ticks; } catch { }
            try
            {
                var m = p.MainModule;
                if (m != null)
                {
                    modBase = (ulong)m.BaseAddress;
                    modSize = (ulong)m.ModuleMemorySize;
                    module = m.ModuleName;
                    name = m.ModuleName;
                }
            }
            catch { /* sem módulo: só endereços temporários */ }
        }
        catch (ArgumentException)
        {
            CloseHandle(h);
            throw new InvalidOperationException("O processo do jogo não está mais aberto.");
        }
        return new ProcessMemory(h, pid, name, modBase, modSize, module, start);
    }

    public IReadOnlyList<MemoryRegion> GetRegions()
    {
        var list = new List<MemoryRegion>();
        ulong addr = 0x10000;
        const ulong max = 0x7FFF_FFFF_0000;
        while (addr < max)
        {
            if (VirtualQueryEx(_handle, (IntPtr)(long)addr, out var mbi, (UIntPtr)(uint)sizeof(MEMORY_BASIC_INFORMATION)) == UIntPtr.Zero)
                break;
            ulong b = (ulong)(long)mbi.BaseAddress;
            ulong size = (ulong)mbi.RegionSize;
            if (size == 0) break;
            const uint writable = PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
            const uint excluded = PAGE_GUARD | PAGE_NOACCESS | PAGE_NOCACHE | PAGE_WRITECOMBINE;
            if (mbi.State == MEM_COMMIT && (mbi.Protect & writable) != 0 && (mbi.Protect & excluded) == 0 &&
                (mbi.Type == MEM_PRIVATE || mbi.Type == MEM_IMAGE))
            {
                bool isStatic = mbi.Type == MEM_IMAGE && StaticBase != 0 && b >= StaticBase && b < _moduleEnd;
                list.Add(new MemoryRegion(b, (long)size, isStatic));
            }
            addr = b + size;
        }
        return list;
    }

    public int Read(ulong address, Span<byte> buffer)
    {
        if (_handle == IntPtr.Zero || buffer.Length == 0) return 0;
        fixed (byte* p = buffer)
        {
            // Em falha parcial (ERROR_PARTIAL_COPY) "read" ainda diz quantos bytes vieram.
            ReadProcessMemory(_handle, (IntPtr)(long)address, p, (UIntPtr)(uint)buffer.Length, out var read);
            return (int)Math.Min((ulong)buffer.Length, (ulong)read);
        }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) { CloseHandle(_handle); _handle = IntPtr.Zero; }
    }
}
