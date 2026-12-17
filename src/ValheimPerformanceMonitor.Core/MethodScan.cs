using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace ValheimPerformanceMonitor.Core
{
    // Checks a method can be compiled before Diagnose patches it. A method whose code refers to a
    // type from a missing assembly fails in the JIT, and inside Harmony.Patch that closes the game.
    public static class MethodScan
    {
        // False when the method, its type or anything its code refers to cannot be loaded.
        public static bool Resolvable(MethodBase method)
        {
            try
            {
                for (Type t = method.DeclaringType; t != null; t = t.DeclaringType)
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (f.FieldType == null) return false;
                foreach (ParameterInfo p in method.GetParameters()) if (p.ParameterType == null) return false;
                var info = method as MethodInfo;
                if (info != null && info.ReturnType == null) return false;
                MethodBody body = method.GetMethodBody();
                if (body == null) return false;
                foreach (LocalVariableInfo local in body.LocalVariables) if (local.LocalType == null) return false;
                Type declaring = method.DeclaringType;
                Type[] typeArgs = declaring != null && declaring.IsGenericType ? declaring.GetGenericArguments() : null;
                Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
                foreach (int token in IlMemberTokens(body.GetILAsByteArray()))
                    if (method.Module.ResolveMember(token, typeArgs, methodArgs) == null) return false;
                return true;
            }
            catch (Exception) { return false; }
        }

        private static OpCode[] oneByteOps, twoByteOps;

        // Metadata tokens of the fields, methods and types an IL body refers to.
        public static List<int> IlMemberTokens(byte[] il)
        {
            if (oneByteOps == null)
            {
                var one = new OpCode[256];
                var two = new OpCode[256];
                foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    var op = (OpCode)f.GetValue(null);
                    ushort value = unchecked((ushort)op.Value);
                    if (op.Size == 1) one[value] = op; else two[value & 0xFF] = op;
                }
                twoByteOps = two;
                oneByteOps = one;
            }
            var tokens = new List<int>();
            if (il == null) return tokens;
            int i = 0;
            while (i < il.Length)
            {
                OpCode op;
                byte b = il[i++];
                if (b == 0xFE) { if (i >= il.Length) break; op = twoByteOps[il[i++]]; }
                else op = oneByteOps[b];
                if (op.Size == 0) break; // Unknown byte: stop rather than misread the rest.
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: i += 8; break;
                    case OperandType.InlineSwitch:
                        if (i + 4 > il.Length) return tokens;
                        i += 4 + 4 * BitConverter.ToInt32(il, i);
                        break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineType:
                    case OperandType.InlineTok:
                        if (i + 4 > il.Length) return tokens;
                        tokens.Add(BitConverter.ToInt32(il, i));
                        i += 4;
                        break;
                    default: i += 4; break; // Branch targets, int32, float32, strings, signatures.
                }
            }
            return tokens;
        }
    }
}
