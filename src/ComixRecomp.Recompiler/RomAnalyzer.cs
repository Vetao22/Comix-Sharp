using System.Text.RegularExpressions;

namespace ComixRecomp.Recompiler;

public sealed record BasicBlock(uint Start, uint End, List<DecodedInsn> Instructions);

public sealed record AnalysisResult(
    List<BasicBlock> Blocks,
    Dictionary<uint, DecodedInsn> Instructions,
    HashSet<uint> Functions);

/// <summary>
/// Discovers all reachable 68000 code in the Comix Zone ROM using:
/// 1) Vector table seeds + recursive CFG following branches, calls, and TRAP #1 inline words
/// 2) Code pointer extraction (LEA/PEA/MOVE.L #addr and ROM pointer tables pointing into the known code regions)
/// 3) Guarded linear sweep over Comix Zone's kernel ($002000-$0037E2) and main code ($1CB460-$1E6000).
/// </summary>
public static class RomAnalyzer
{
    private static bool IsCodeZone(uint addr) =>
        (addr >= 0x002000 && addr < 0x0037E2) ||
        (addr >= 0x1CB460 && addr < 0x1E6000);

    public static AnalysisResult Analyze(byte[] rom)
    {
        var insns = new Dictionary<uint, DecodedInsn>();
        var funcs = new HashSet<uint>();
        var queue = new Queue<uint>();
        var visited = new HashSet<uint>();

        void Enqueue(uint addr, bool isFunc)
        {
            if (addr < 0x200 || addr >= (uint)rom.Length || (addr & 1) != 0) return;
            if (isFunc) funcs.Add(addr);
            if (visited.Add(addr)) queue.Enqueue(addr);
        }

        // 1) Vector table seeds (skip reserved ASCII easter egg vectors 12..23)
        for (int v = 1; v < 48; v++)
        {
            if (v >= 12 && v <= 23) continue;
            uint addr = M68kDecoder.ReadU32(rom, (uint)(v * 4));
            if (addr >= 0x200 && addr < (uint)rom.Length) Enqueue(addr, true);
        }

        // 2) Scan ROM for word-aligned 32-bit pointers into the code zones (thread entry points, jump tables)
        for (uint p = 0; p + 4 <= (uint)rom.Length; p += 2)
        {
            uint val = M68kDecoder.ReadU32(rom, p);
            if ((val & 1) == 0 && IsCodeZone(val))
                Enqueue(val, true);
        }

        // 3) Recursive CFG discovery
        void DrainQueue()
        {
            while (queue.Count > 0)
            {
                uint pc = queue.Dequeue();
                while (pc < (uint)rom.Length && !insns.ContainsKey(pc))
                {
                    if (!M68kDecoder.TryDecode(rom, pc, out var di)) break;
                    insns[pc] = di;

                    // Extract any 32-bit immediate ROM addresses inside this instruction
                    if (di.Size >= 6)
                    {
                        for (uint off = 2; off + 4 <= (uint)di.Size; off += 2)
                        {
                            uint imm = M68kDecoder.ReadU32(rom, pc + off);
                            if ((imm & 1) == 0 && IsCodeZone(imm)) Enqueue(imm, true);
                        }
                    }

                    if (di.Target is uint t && t < (uint)rom.Length && (t & 1) == 0)
                    {
                        Enqueue(t, di.Kind == InsnKind.Call);
                    }

                    uint next = pc + (uint)di.Size;
                    if (di.Kind == InsnKind.Trap1) next += 2; // Comix Zone TRAP #1 inline argument word!

                    if (di.EndsBlock) break;
                    pc = next;
                }
            }
        }

        DrainQueue();

        // 4) Guarded linear sweep over known code regions for unreferenced jump-table cases
        foreach (var (lo, hi) in new[] { (0x002000u, 0x0037E2u), (0x1CB460u, 0x1E6000u) })
        {
            uint pc = lo;
            while (pc < hi)
            {
                if (insns.TryGetValue(pc, out var existing))
                {
                    pc += (uint)existing.Size + (existing.Kind == InsnKind.Trap1 ? 2u : 0u);
                    continue;
                }
                if (!M68kDecoder.TryDecode(rom, pc, out var di))
                {
                    pc += 2;
                    continue;
                }
                if (di.Kind == InsnKind.LineF && di.Opcode == 0xF000)
                {
                    // Skip null-terminated ASCII debug assert string aligned to word
                    uint p = pc + 2;
                    while (p < hi && rom[p] != 0 && rom[p] >= 32 && rom[p] < 127) p++;
                    if (p < hi && rom[p] == 0) p++;
                    if ((p & 1) != 0) p++;
                    insns[pc] = di;
                    pc = p;
                    continue;
                }
                Enqueue(pc, false);
                DrainQueue();
                pc += (uint)di.Size + (di.Kind == InsnKind.Trap1 ? 2u : 0u);
            }
        }

        // Build sorted basic blocks
        var sortedAddrs = insns.Keys.OrderBy(a => a).ToArray();
        var branchTargets = new HashSet<uint>(funcs);
        foreach (var di in insns.Values)
            if (di.Target is uint t) branchTargets.Add(t);

        var blocks = new List<BasicBlock>();
        var cur = new List<DecodedInsn>();
        uint curStart = 0;

        foreach (uint addr in sortedAddrs)
        {
            var di = insns[addr];
            if (cur.Count > 0)
            {
                var prev = cur[^1];
                uint expectedNext = prev.Address + (uint)prev.Size + (prev.Kind == InsnKind.Trap1 ? 2u : 0u);
                if (prev.EndsBlock || addr != expectedNext || branchTargets.Contains(addr))
                {
                    blocks.Add(new BasicBlock(curStart, expectedNext, cur));
                    cur = new List<DecodedInsn>();
                }
            }
            if (cur.Count == 0) curStart = addr;
            cur.Add(di);
        }
        if (cur.Count > 0)
        {
            var last = cur[^1];
            blocks.Add(new BasicBlock(curStart, last.Address + (uint)last.Size, cur));
        }

        return new AnalysisResult(blocks, insns, funcs);
    }
}
