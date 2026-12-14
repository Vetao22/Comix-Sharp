using System.Text;

namespace ComixRecomp.Recompiler;

/// <summary>
/// Translates discovered 68000 basic blocks into optimized, chunked C# files inside
/// namespace ComixZone.Recompiled. Uses direct C# lowering for hot instructions and
/// falls back cleanly to cpu.StepAt(pc) for edge/complex opcodes so 100% of the ISA is exact.
/// </summary>
public static class CSharpEmitter
{
    public const int InstructionsPerChunk = 256;
    public const int ChunksPerFile = 16;

    public static List<(string FileName, string Source)> Emit(byte[] rom, AnalysisResult analysis)
    {
        var sortedInsns = analysis.Instructions.Values.OrderBy(i => i.Address).ToList();
        var chunkIndexByAddr = new Dictionary<uint, int>(sortedInsns.Count);
        var chunks = new List<List<DecodedInsn>>();

        for (int i = 0; i < sortedInsns.Count; i += InstructionsPerChunk)
        {
            int count = Math.Min(InstructionsPerChunk, sortedInsns.Count - i);
            var chunk = sortedInsns.GetRange(i, count);
            int cIdx = chunks.Count + 1;
            chunks.Add(chunk);
            foreach (var insn in chunk) chunkIndexByAddr[insn.Address] = cIdx;
        }

        var files = new List<(string, string)>();

        var disp = new StringBuilder(64 * 1024);
        disp.AppendLine("using System.Runtime.CompilerServices;");
        disp.AppendLine("using ComixRecomp.Core.Cpu;");
        disp.AppendLine();
        disp.AppendLine("namespace ComixZone.Recompiled;");
        disp.AppendLine();
        disp.AppendLine("public static partial class Program");
        disp.AppendLine("{");
        disp.AppendLine("    private static readonly ushort[] ChunkMap = BuildChunkMap();");
        disp.AppendLine();
        disp.AppendLine("    private static ushort[] BuildChunkMap()");
        disp.AppendLine("    {");
        disp.AppendLine("        var m = new ushort[0x100000];");
        for (int c = 0; c < chunks.Count; c++)
        {
            disp.Append($"        SetChunk(m, {c + 1}, new uint[] {{");
            int col = 0;
            foreach (var insn in chunks[c])
            {
                if (col > 0) disp.Append(',');
                if (col++ % 12 == 0) disp.Append("\n            ");
                disp.Append($"0x{insn.Address:X6}u");
            }
            disp.AppendLine(" });");
        }
        disp.AppendLine("        return m;");
        disp.AppendLine("    }");
        disp.AppendLine();
        disp.AppendLine("    private static void SetChunk(ushort[] m, ushort id, uint[] addrs)");
        disp.AppendLine("    {");
        disp.AppendLine("        foreach (uint a in addrs) m[a >> 1] = id;");
        disp.AppendLine("    }");
        disp.AppendLine();
        disp.AppendLine("    public static bool TryRun(M68k cpu, int limit)");
        disp.AppendLine("    {");
        disp.AppendLine("        uint pc = cpu.PC;");
        disp.AppendLine("        if (pc >= 0x200000u || (pc & 1) != 0) return false;");
        disp.AppendLine("        ushort cid = ChunkMap[pc >> 1];");
        disp.AppendLine("        if (cid == 0) return false;");
        disp.AppendLine("        while (cpu.Cycles < limit && !cpu.Stopped && !(cpu.PendingIrq > cpu.IntMask || cpu.PendingIrq == 7))");
        disp.AppendLine("        {");
        disp.AppendLine("            pc = cpu.PC;");
        disp.AppendLine("            if (pc >= 0x200000u || (pc & 1) != 0) return true;");
        disp.AppendLine("            cid = ChunkMap[pc >> 1];");
        disp.AppendLine("            if (cid == 0) return true;");
        disp.AppendLine("            if (!Dispatch(cid, cpu, limit)) return true;");
        disp.AppendLine("        }");
        disp.AppendLine("        return true;");
        disp.AppendLine("    }");
        disp.AppendLine();
        disp.AppendLine("    [MethodImpl(MethodImplOptions.AggressiveInlining)]");
        disp.AppendLine("    private static bool Dispatch(ushort cid, M68k cpu, int limit)");
        disp.AppendLine("    {");
        disp.AppendLine("        return cid switch");
        disp.AppendLine("        {");
        for (int c = 0; c < chunks.Count; c++)
            disp.AppendLine($"            {c + 1} => Chunk_{c + 1}(cpu, limit),");
        disp.AppendLine("            _ => false,");
        disp.AppendLine("        };");
        disp.AppendLine("    }");
        disp.AppendLine("}");
        files.Add(("Dispatcher.g.cs", disp.ToString()));

        for (int f = 0; f < chunks.Count; f += ChunksPerFile)
        {
            var sb = new StringBuilder(128 * 1024);
            sb.AppendLine("using System.Runtime.CompilerServices;");
            sb.AppendLine("using ComixRecomp.Core.Cpu;");
            sb.AppendLine();
            sb.AppendLine("namespace ComixZone.Recompiled;");
            sb.AppendLine();
            sb.AppendLine("public static partial class Program");
            sb.AppendLine("{");

            int end = Math.Min(chunks.Count, f + ChunksPerFile);
            for (int c = f; c < end; c++)
                EmitChunk(sb, c + 1, chunks[c], rom, chunkIndexByAddr);

            sb.AppendLine("}");
            files.Add(($"Chunks_{f / ChunksPerFile:D3}.g.cs", sb.ToString()));
        }

        return files;
    }

    private static void EmitChunk(StringBuilder sb, int cid, List<DecodedInsn> list, byte[] rom, Dictionary<uint, int> chunkOf)
    {
        sb.AppendLine($"    private static bool Chunk_{cid}(M68k cpu, int limit)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (cpu.PC)");
        sb.AppendLine("        {");
        foreach (var insn in list)
            sb.AppendLine($"            case 0x{insn.Address:X6}u: goto L_{insn.Address:X6};");
        sb.AppendLine("            default: return false;");
        sb.AppendLine("        }");

        for (int idx = 0; idx < list.Count; idx++)
        {
            var insn = list[idx];
            uint nextSequential = insn.Address + (uint)insn.Size + (insn.Kind == InsnKind.Trap1 ? 2u : 0u);
            uint? fallthroughSameChunk = (idx + 1 < list.Count && list[idx + 1].Address == nextSequential) ? nextSequential : null;

            sb.AppendLine($"    L_{insn.Address:X6}:");
            EmitInsn(sb, insn, cid, rom, chunkOf, nextSequential, fallthroughSameChunk);
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitJumpOrFallthrough(StringBuilder sb, uint target, int currentCid, Dictionary<uint, int> chunkOf, bool checkSlice)
    {
        if (chunkOf.TryGetValue(target, out int targetCid) && targetCid == currentCid)
        {
            if (checkSlice)
                sb.AppendLine($"        if (cpu.Cycles >= limit || cpu.PendingIrq > cpu.IntMask) {{ cpu.PC = 0x{target:X6}u; return true; }}");
            sb.AppendLine($"        goto L_{target:X6};");
        }
        else
        {
            sb.AppendLine($"        cpu.PC = 0x{target:X6}u;");
            sb.AppendLine("        return true;");
        }
    }

    private static void EmitInsn(StringBuilder sb, DecodedInsn insn, int cid, byte[] rom, Dictionary<uint, int> chunkOf,
        uint nextPc, uint? fallthrough)
    {
        ushort op = insn.Opcode;
        uint pc = insn.Address;
        int top = op >> 12;

        bool lowered = true;
        switch (top)
        {
            case 0x0 when (op & 0xFF00) == 0x0C00 && ((op >> 6) & 3) != 3: // CMPI
                lowered = TryLowerCmpi(op, pc, rom, sb);
                break;

            case 0x7 when (op & 0x0100) == 0: // MOVEQ
                {
                    int rx = (op >> 9) & 7;
                    int imm = (sbyte)(op & 0xFF);
                    sb.AppendLine($"        {{ uint v = unchecked((uint){imm}); cpu.D[{rx}] = v; cpu.Logic32(v); cpu.Cycles += 4; cpu.TotalInstructions++; }}");
                    break;
                }

            case 0x4 when op == 0x4E71: // NOP
                sb.AppendLine("        cpu.Cycles += 4; cpu.TotalInstructions++;");
                break;

            case 0x4 when op == 0x4E75: // RTS
                sb.AppendLine("        cpu.PC = cpu.Pop32(); cpu.Cycles += 16; cpu.TotalInstructions++; return true;");
                return;

            case 0x4 when op == 0x4E73: // RTE
                sb.AppendLine($"        if (!cpu.S) {{ cpu.StepAt(0x{pc:X6}u); return true; }}");
                sb.AppendLine("        { ushort nsr = (ushort)(cpu.Pop16() & 0xA71Fu); cpu.PC = cpu.Pop32(); cpu.SR = nsr; cpu.Cycles += 20; cpu.TotalInstructions++; return true; }");
                return;

            case 0x4 when (op & 0xFF00) == 0x4A00 && ((op >> 6) & 3) != 3: // TST
                lowered = TryLowerTst(op, pc, rom, sb);
                break;

            case 0x4 when (op & 0xFF00) == 0x4200 && ((op >> 6) & 3) != 3: // CLR
                lowered = TryLowerClr(op, pc, rom, sb);
                break;

            case 0x4 when (op & 0xFFF8) == 0x4840: // SWAP
                {
                    int r = op & 7;
                    sb.AppendLine($"        {{ uint v = (cpu.D[{r}] >> 16) | (cpu.D[{r}] << 16); cpu.D[{r}] = v; cpu.Logic32(v); cpu.Cycles += 4; cpu.TotalInstructions++; }}");
                    break;
                }

            case 0x4 when (op & 0xFFF8) == 0x4880: // EXT.W
                {
                    int r = op & 7;
                    sb.AppendLine($"        {{ uint v = (ushort)(sbyte)cpu.D[{r}]; cpu.WriteReg({r}, v, 2); cpu.Logic16(v); cpu.Cycles += 4; cpu.TotalInstructions++; }}");
                    break;
                }

            case 0x4 when (op & 0xFFF8) == 0x48C0: // EXT.L
                {
                    int r = op & 7;
                    sb.AppendLine($"        {{ uint v = (uint)(short)cpu.D[{r}]; cpu.D[{r}] = v; cpu.Logic32(v); cpu.Cycles += 4; cpu.TotalInstructions++; }}");
                    break;
                }

            case 0x4 when (op & 0xFFF8) == 0x4E50: // LINK
                {
                    int r = op & 7;
                    int disp = (short)M68kDecoder.ReadU16(rom, pc + 2);
                    sb.AppendLine($"        {{ uint old = cpu.A[{r}]; cpu.Push32(old); cpu.A[{r}] = cpu.A[7]; cpu.A[7] = unchecked((uint)(cpu.A[7] + ({disp}))); cpu.Cycles += 16; cpu.TotalInstructions++; }}");
                    break;
                }

            case 0x4 when (op & 0xFFF8) == 0x4E58: // UNLK
                {
                    int r = op & 7;
                    sb.AppendLine($"        cpu.A[7] = cpu.A[{r}]; cpu.A[{r}] = cpu.Pop32(); cpu.Cycles += 12; cpu.TotalInstructions++;");
                    break;
                }

            case 0x4 when (op & 0x01C0) == 0x01C0 && TryFormatControlEa(op, pc, rom, out string? leaExpr, out int leaCyc): // LEA
                {
                    int ax = (op >> 9) & 7;
                    sb.AppendLine($"        cpu.A[{ax}] = {leaExpr}; cpu.Cycles += {4 + leaCyc}; cpu.TotalInstructions++;");
                    break;
                }

            case 0x4 when (op & 0xFFC0) == 0x4840 && TryFormatControlEa(op, pc, rom, out string? peaExpr, out int peaCyc): // PEA
                {
                    sb.AppendLine($"        cpu.Push32({peaExpr}); cpu.Cycles += {8 + peaCyc}; cpu.TotalInstructions++;");
                    break;
                }

            case 0x4 when op == 0x4E41: // TRAP #1
                sb.AppendLine($"        cpu.TotalInstructions++; cpu.Exception(33, 0x{pc + 2:X6}u); return true;");
                return;

            case 0x6: // BRA / BSR / Bcc
                {
                    int cc = (op >> 8) & 0xF;
                    uint target = insn.Target!.Value;
                    if (cc == 0)
                    {
                        sb.AppendLine("        cpu.Cycles += 10; cpu.TotalInstructions++;");
                        EmitJumpOrFallthrough(sb, target, cid, chunkOf, target <= pc);
                        return;
                    }
                    if (cc == 1)
                    {
                        sb.AppendLine($"        cpu.Push32(0x{nextPc:X6}u); cpu.Cycles += 18; cpu.TotalInstructions++;");
                        EmitJumpOrFallthrough(sb, target, cid, chunkOf, true);
                        return;
                    }
                    int notTakenCyc = (op & 0xFF) == 0 ? 12 : 8;
                    sb.AppendLine("        cpu.TotalInstructions++;");
                    sb.AppendLine($"        if (cpu.Cond({cc})) {{ cpu.Cycles += 10;");
                    EmitJumpOrFallthrough(sb, target, cid, chunkOf, target <= pc);
                    sb.AppendLine("        }");
                    sb.AppendLine($"        cpu.Cycles += {notTakenCyc};");
                    break;
                }

            case 0x4 when (op & 0xFFC0) == 0x4E80 && insn.Target is uint jsrTgt: // static JSR
                {
                    int jsrCyc = ((op & 0x3F) == 0x39) ? 20 : 16;
                    sb.AppendLine($"        cpu.Push32(0x{nextPc:X6}u); cpu.Cycles += {jsrCyc}; cpu.TotalInstructions++; cpu.PC = 0x{jsrTgt:X6}u; return true;");
                    return;
                }

            case 0x4 when (op & 0xFFC0) == 0x4EC0 && insn.Target is uint jmpTgt: // static JMP
                {
                    int jmpCyc = ((op & 0x3F) == 0x39) ? 16 : 12;
                    sb.AppendLine($"        cpu.Cycles += {jmpCyc}; cpu.TotalInstructions++;");
                    EmitJumpOrFallthrough(sb, jmpTgt, cid, chunkOf, jmpTgt <= pc);
                    return;
                }

            case 0x5 when ((op >> 6) & 3) == 3 && ((op >> 3) & 7) == 1: // DBcc
                {
                    int cc = (op >> 8) & 0xF;
                    int r = op & 7;
                    uint target = insn.Target!.Value;
                    sb.AppendLine("        cpu.TotalInstructions++;");
                    if (cc == 1)
                    {
                        sb.AppendLine($"        {{ ushort c = unchecked((ushort)((cpu.D[{r}] & 0xFFFFu) - 1u)); cpu.WriteReg({r}, c, 2);");
                        sb.AppendLine("          if (c != 0xFFFFu) { cpu.Cycles += 10;");
                        EmitJumpOrFallthrough(sb, target, cid, chunkOf, target <= pc);
                        sb.AppendLine("          }");
                        sb.AppendLine("          cpu.Cycles += 14; }");
                    }
                    else
                    {
                        sb.AppendLine($"        if (!cpu.Cond({cc})) {{ ushort c = unchecked((ushort)((cpu.D[{r}] & 0xFFFFu) - 1u)); cpu.WriteReg({r}, c, 2);");
                        sb.AppendLine("          if (c != 0xFFFFu) { cpu.Cycles += 10;");
                        EmitJumpOrFallthrough(sb, target, cid, chunkOf, target <= pc);
                        sb.AppendLine("          } cpu.Cycles += 14; } else cpu.Cycles += 12;");
                    }
                    break;
                }

            case 0x5 when ((op >> 6) & 3) != 3 && ((op >> 3) & 7) <= 1: // ADDQ/SUBQ Dn/An
                {
                    int sb5 = (op >> 6) & 3;
                    int sz = sb5 == 0 ? 1 : sb5 == 1 ? 2 : 4;
                    uint q = (uint)((op >> 9) & 7); if (q == 0) q = 8;
                    bool isSub = (op & 0x0100) != 0;
                    int mode = (op >> 3) & 7;
                    int r = op & 7;
                    if (mode == 1)
                        sb.AppendLine($"        cpu.A[{r}] = unchecked(cpu.A[{r}] {(isSub ? '-' : '+')} {q}u); cpu.Cycles += 8; cpu.TotalInstructions++;");
                    else
                        sb.AppendLine($"        cpu.WriteReg({r}, cpu.{(isSub ? "Sub" : "Add")}({q}u, cpu.ReadReg({r}, {sz}), {sz}), {sz}); cpu.Cycles += {(sz == 4 ? 8 : 4)}; cpu.TotalInstructions++;");
                    break;
                }

            case 0x1 or 0x2 or 0x3 when TryLowerMove(op, pc, rom, sb):
                break;

            case 0x8 or 0x9 or 0xB or 0xC or 0xD when TryLowerAluEaToReg(top, op, pc, rom, sb):
                break;

            default:
                lowered = false;
                break;
        }

        if (!lowered)
        {
            sb.AppendLine($"        cpu.StepAt(0x{pc:X6}u);");
            if (insn.EndsBlock)
            {
                sb.AppendLine("        return true;");
                return;
            }
            sb.AppendLine($"        if (cpu.PC != 0x{nextPc:X6}u) return true;");
        }

        if (fallthrough is uint ft)
        {
            sb.AppendLine($"        if (cpu.Cycles >= limit || cpu.PendingIrq > cpu.IntMask) {{ cpu.PC = 0x{ft:X6}u; return true; }}");
        }
        else
        {
            sb.AppendLine($"        cpu.PC = 0x{nextPc:X6}u;");
            sb.AppendLine("        return true;");
        }
    }

    private static bool TryLowerTst(ushort op, uint pc, byte[] rom, StringBuilder sb)
    {
        int sz = ((op >> 6) & 3) switch { 0 => 1, 1 => 2, _ => 4 };
        int mode = (op >> 3) & 7;
        int reg = op & 7;
        if (mode == 1 || (mode == 7 && reg == 4)) return false;
        if (!TryFormatSimpleRead(mode, reg, sz, pc + 2, rom, out string expr, out _, out int rCyc)) return false;
        sb.AppendLine($"        cpu.Logic({expr}, {sz}); cpu.Cycles += {4 + rCyc}; cpu.TotalInstructions++;");
        return true;
    }

    private static bool TryLowerClr(ushort op, uint pc, byte[] rom, StringBuilder sb)
    {
        int sz = ((op >> 6) & 3) switch { 0 => 1, 1 => 2, _ => 4 };
        int mode = (op >> 3) & 7;
        int reg = op & 7;
        if (mode == 0)
        {
            sb.AppendLine($"        cpu.WriteReg({reg}, 0u, {sz}); cpu.Logic(0u, {sz}); cpu.Cycles += 4; cpu.TotalInstructions++;");
            return true;
        }
        if (mode == 2)
        {
            sb.AppendLine($"        {{ uint ea = cpu.A[{reg}]; _ = cpu.ReadMem(ea, {sz}); cpu.WriteMem(ea, 0u, {sz}); cpu.Logic(0u, {sz}); cpu.Cycles += {8 + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        if (mode == 5)
        {
            int d = (short)M68kDecoder.ReadU16(rom, pc + 2);
            sb.AppendLine($"        {{ uint ea = unchecked((uint)(cpu.A[{reg}] + ({d}))); _ = cpu.ReadMem(ea, {sz}); cpu.WriteMem(ea, 0u, {sz}); cpu.Logic(0u, {sz}); cpu.Cycles += {12 + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        return false;
    }

    private static bool TryLowerCmpi(ushort op, uint pc, byte[] rom, StringBuilder sb)
    {
        int sz = ((op >> 6) & 3) switch { 0 => 1, 1 => 2, _ => 4 };
        int mode = (op >> 3) & 7;
        int reg = op & 7;
        if (mode == 1 || (mode == 7 && reg == 4)) return false;
        uint imm = sz == 4 ? M68kDecoder.ReadU32(rom, pc + 2)
                 : sz == 1 ? (uint)(M68kDecoder.ReadU16(rom, pc + 2) & 0xFF)
                 : M68kDecoder.ReadU16(rom, pc + 2);
        int immBytes = sz == 4 ? 4 : 2;
        if (!TryFormatSimpleRead(mode, reg, sz, pc + 2 + (uint)immBytes, rom, out string dstExpr, out _, out int rCyc))
            return false;
        int immCyc = sz == 4 ? 8 : 4;
        sb.AppendLine($"        cpu.Cmp(0x{imm:X}u, {dstExpr}, {sz}); cpu.Cycles += {immCyc + rCyc}; cpu.TotalInstructions++;");
        return true;
    }

    private static bool TryLowerAluEaToReg(int top, ushort op, uint pc, byte[] rom, StringBuilder sb)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        // ADDA / SUBA / CMPA
        if ((top == 0x9 || top == 0xB || top == 0xD) && (opm == 3 || opm == 7))
        {
            int sz = opm == 3 ? 2 : 4;
            if (!TryFormatSimpleRead(mode, rm, sz, pc + 2, rom, out string srcExpr, out _, out int rCyc))
                return false;
            string valExpr = sz == 2 ? $"unchecked((uint)(short)({srcExpr}))" : srcExpr;
            if (top == 0xB) // CMPA
                sb.AppendLine($"        cpu.Cmp({valExpr}, cpu.A[{reg}], 4); cpu.Cycles += {6 + rCyc}; cpu.TotalInstructions++;");
            else
            {
                char sign = top == 0xD ? '+' : '-';
                sb.AppendLine($"        cpu.A[{reg}] = unchecked(cpu.A[{reg}] {sign} ({valExpr})); cpu.Cycles += {(sz == 4 ? 8 : 12) + rCyc}; cpu.TotalInstructions++;");
            }
            return true;
        }

        // Only ea -> Dn (opm = 0, 1, 2)
        if (opm >= 3) return false;
        int opSz = opm == 0 ? 1 : opm == 1 ? 2 : 4;
        if (!TryFormatSimpleRead(mode, rm, opSz, pc + 2, rom, out string sExpr, out _, out int srcCyc))
            return false;

        switch (top)
        {
            case 0xD: // ADD
                sb.AppendLine($"        cpu.WriteReg({reg}, cpu.Add({sExpr}, cpu.ReadReg({reg}, {opSz}), {opSz}), {opSz}); cpu.Cycles += {(opSz == 4 && mode <= 1 ? 8 : 4) + srcCyc}; cpu.TotalInstructions++;");
                return true;
            case 0x9: // SUB
                sb.AppendLine($"        cpu.WriteReg({reg}, cpu.Sub({sExpr}, cpu.ReadReg({reg}, {opSz}), {opSz}), {opSz}); cpu.Cycles += {(opSz == 4 && mode <= 1 ? 8 : 4) + srcCyc}; cpu.TotalInstructions++;");
                return true;
            case 0xB: // CMP
                sb.AppendLine($"        cpu.Cmp({sExpr}, cpu.ReadReg({reg}, {opSz}), {opSz}); cpu.Cycles += {(opSz == 4 ? 6 : 4) + srcCyc}; cpu.TotalInstructions++;");
                return true;
            case 0xC: // AND
                sb.AppendLine($"        {{ uint r = ({sExpr} & cpu.ReadReg({reg}, {opSz})) & {MaskLit(opSz)}; cpu.Logic(r, {opSz}); cpu.WriteReg({reg}, r, {opSz}); cpu.Cycles += {(opSz == 4 && mode <= 1 ? 8 : 4) + srcCyc}; cpu.TotalInstructions++; }}");
                return true;
            case 0x8: // OR
                sb.AppendLine($"        {{ uint r = ({sExpr} | cpu.ReadReg({reg}, {opSz})) & {MaskLit(opSz)}; cpu.Logic(r, {opSz}); cpu.WriteReg({reg}, r, {opSz}); cpu.Cycles += {(opSz == 4 && mode <= 1 ? 8 : 4) + srcCyc}; cpu.TotalInstructions++; }}");
                return true;
            default:
                return false;
        }
    }

    private static string MaskLit(int sz) => sz == 1 ? "0xFFu" : sz == 2 ? "0xFFFFu" : "0xFFFFFFFFu";

    private static bool TryFormatControlEa(ushort op, uint pc, byte[] rom, out string expr, out int cyc)
    {
        int mode = (op >> 3) & 7;
        int reg = op & 7;
        switch (mode)
        {
            case 2: expr = $"cpu.A[{reg}]"; cyc = 0; return true;
            case 5:
                {
                    int d = (short)M68kDecoder.ReadU16(rom, pc + 2);
                    expr = $"unchecked((uint)(cpu.A[{reg}] + ({d})))";
                    cyc = 4; return true;
                }
            case 7 when reg == 0:
                expr = $"0x{unchecked((uint)(short)M68kDecoder.ReadU16(rom, pc + 2)):X8}u";
                cyc = 4; return true;
            case 7 when reg == 1:
                expr = $"0x{M68kDecoder.ReadU32(rom, pc + 2):X8}u";
                cyc = 8; return true;
            case 7 when reg == 2:
                {
                    uint target = (uint)(pc + 2 + (short)M68kDecoder.ReadU16(rom, pc + 2));
                    expr = $"0x{target:X8}u";
                    cyc = 4; return true;
                }
            default:
                expr = ""; cyc = 0; return false;
        }
    }

    private static bool TryLowerMove(ushort op, uint pc, byte[] rom, StringBuilder sb)
    {
        int top = op >> 12;
        int sz = top == 1 ? 1 : top == 2 ? 4 : 2;
        int srcMode = (op >> 3) & 7;
        int srcReg = op & 7;
        int dstMode = (op >> 6) & 7;
        int dstReg = (op >> 9) & 7;

        if (!TryFormatSimpleRead(srcMode, srcReg, sz, pc + 2, rom, out string srcExpr, out int extUsed, out int rCyc))
            return false;

        uint dstOff = pc + 2 + (uint)extUsed;
        if (dstMode == 1)
        {
            string valExpr = sz == 2 ? $"unchecked((uint)(short)({srcExpr}))" : srcExpr;
            sb.AppendLine($"        cpu.A[{dstReg}] = {valExpr}; cpu.Cycles += {4 + rCyc}; cpu.TotalInstructions++;");
            return true;
        }
        if (dstMode == 0)
        {
            sb.AppendLine($"        {{ uint v = {srcExpr}; cpu.Logic(v, {sz}); cpu.WriteReg({dstReg}, v, {sz}); cpu.Cycles += {4 + rCyc}; cpu.TotalInstructions++; }}");
            return true;
        }
        if (dstMode == 2)
        {
            sb.AppendLine($"        {{ uint v = {srcExpr}; cpu.Logic(v, {sz}); cpu.WriteMem(cpu.A[{dstReg}], v, {sz}); cpu.Cycles += {8 + rCyc + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        if (dstMode == 3) // (An)+
        {
            int step = sz == 1 && dstReg == 7 ? 2 : sz;
            sb.AppendLine($"        {{ uint v = {srcExpr}; uint da = cpu.A[{dstReg}]; cpu.A[{dstReg}] = unchecked(da + {step}u); cpu.Logic(v, {sz}); cpu.WriteMem(da, v, {sz}); cpu.Cycles += {8 + rCyc + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        if (dstMode == 4) // -(An)
        {
            int step = sz == 1 && dstReg == 7 ? 2 : sz;
            sb.AppendLine($"        {{ uint v = {srcExpr}; uint da = unchecked(cpu.A[{dstReg}] - {step}u); cpu.A[{dstReg}] = da; cpu.Logic(v, {sz}); cpu.WriteMem(da, v, {sz}); cpu.Cycles += {10 + rCyc + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        if (dstMode == 5)
        {
            int d = (short)M68kDecoder.ReadU16(rom, dstOff);
            sb.AppendLine($"        {{ uint v = {srcExpr}; cpu.Logic(v, {sz}); cpu.WriteMem(unchecked((uint)(cpu.A[{dstReg}] + ({d}))), v, {sz}); cpu.Cycles += {12 + rCyc + (sz == 4 ? 4 : 0)}; cpu.TotalInstructions++; }}");
            return true;
        }
        return false;
    }

    private static bool TryFormatSimpleRead(int mode, int reg, int sz, uint extAddr, byte[] rom, out string expr, out int extUsed, out int cyc)
    {
        switch (mode)
        {
            case 0: expr = $"cpu.ReadReg({reg}, {sz})"; extUsed = 0; cyc = 0; return true;
            case 1: expr = sz == 2 ? $"(cpu.A[{reg}] & 0xFFFFu)" : $"cpu.A[{reg}]"; extUsed = 0; cyc = 0; return true;
            case 2: expr = $"cpu.ReadMem(cpu.A[{reg}], {sz})"; extUsed = 0; cyc = sz == 4 ? 8 : 4; return true;
            case 3:
                {
                    int step = sz == 1 && reg == 7 ? 2 : sz;
                    expr = $"cpu.ReadMem(((Func<uint>)(() => {{ uint a = cpu.A[{reg}]; cpu.A[{reg}] = unchecked(a + {step}u); return a; }}))(), {sz})";
                    // Avoid delegate allocation! Use CalcEa(3, reg, sz) which is already fast & allocation-free:
                    expr = $"cpu.ReadMem(cpu.CalcEa(3, {reg}, {sz}), {sz})";
                    extUsed = 0; cyc = sz == 4 ? 8 : 4;
                    // CalcEa(3,...) already adds +4 Cycles! So return extra cyc = (sz==4?4:0)
                    cyc = sz == 4 ? 4 : 0;
                    return true;
                }
            case 4:
                expr = $"cpu.ReadMem(cpu.CalcEa(4, {reg}, {sz}), {sz})";
                extUsed = 0; cyc = sz == 4 ? 4 : 0; // CalcEa(4,...) already adds +6 Cycles!
                return true;
            case 5:
                {
                    int d = (short)M68kDecoder.ReadU16(rom, extAddr);
                    expr = $"cpu.ReadMem(unchecked((uint)(cpu.A[{reg}] + ({d}))), {sz})";
                    extUsed = 2; cyc = sz == 4 ? 12 : 8; return true;
                }
            case 7 when reg == 4:
                if (sz == 1) { expr = $"0x{M68kDecoder.ReadU16(rom, extAddr) & 0xFF:X2}u"; extUsed = 2; cyc = 4; return true; }
                if (sz == 2) { expr = $"0x{M68kDecoder.ReadU16(rom, extAddr):X4}u"; extUsed = 2; cyc = 4; return true; }
                expr = $"0x{M68kDecoder.ReadU32(rom, extAddr):X8}u"; extUsed = 4; cyc = 8; return true;
            default:
                expr = ""; extUsed = 0; cyc = 0; return false;
        }
    }
}
