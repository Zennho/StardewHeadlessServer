using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StardewHeadlessServer.Core;

namespace StardewHeadlessServer;

/// <summary>
/// 使用纯托管 Mono.Cecil 对正版 Stardew Valley.dll 执行内存 IL 织入（零磁盘修改、无需 clrjit）。
/// </summary>
internal static class GameAssemblyPatcher
{
    private static readonly object SyncRoot = new();
    private static Assembly? _cachedPatchedAssembly;

    /// <summary>
    /// 从游戏目录读取 Stardew Valley.dll，在内存中织入 11 个无头钩子并加载到当前 AssemblyLoadContext。
    /// </summary>
    internal static Assembly LoadPatchedStardewAssembly(string gameDir, Action<string>? logInfo = null)
    {
        lock (SyncRoot)
        {
            if (_cachedPatchedAssembly != null)
            {
                return _cachedPatchedAssembly;
            }

            var dllPath = Path.Combine(gameDir, "Stardew Valley.dll");
            if (!File.Exists(dllPath))
            {
                throw new FileNotFoundException($"未找到正版游戏程序集: {dllPath}", dllPath);
            }

            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(gameDir);

            using var input = File.OpenRead(dllPath);
            using var asmDef = AssemblyDefinition.ReadAssembly(
                input,
                new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    ReadSymbols = false
                });

            var module = asmDef.MainModule;
            int patchedCount = ApplyIlHooks(module);

            using var output = new MemoryStream();
            asmDef.Write(output);
            output.Position = 0;

            _cachedPatchedAssembly = AssemblyLoadContext.Default.LoadFromStream(output);
            var msg = $"已完成 Stardew Valley.dll 内存 IL 织入（{patchedCount} 项，原文件未修改）。";
            if (logInfo != null)
            {
                logInfo(msg);
            }
            else
            {
                ConsoleLogFormatter.WriteLine("INFO", msg);
            }
            return _cachedPatchedAssembly;
        }
    }

    private static int ApplyIlHooks(ModuleDefinition module)
    {
        int count = 0;

        // 1. Replace: Program.GetSavesFolder()
        ReplaceMethod(
            RequireMethod(module, "StardewValley.Program", "GetSavesFolder", 0),
            ImportHook(module, nameof(HeadlessHooks.OnGetSavesFolder)),
            Array.Empty<int>(),
            includeThis: false,
            returnsValue: true);
        count++;

        // 2. Replace: Program.GetAppDataFolder(string, bool)
        ReplaceMethod(
            RequireMethod(module, "StardewValley.Program", "GetAppDataFolder", 2),
            ImportHook(module, nameof(HeadlessHooks.OnGetAppDataFolder)),
            new[] { 0, 1 },
            includeThis: false,
            returnsValue: true);
        count++;

        // 3. Replace: Game1.InitializeSounds()
        ReplaceMethod(
            RequireMethod(module, "StardewValley.Game1", "InitializeSounds", 0),
            ImportHook(module, nameof(HeadlessHooks.OnInitializeSounds)),
            Array.Empty<int>(),
            includeThis: false,
            returnsValue: false);
        count++;

        // 4. Replace: LidgrenServer.initialize()
        ReplaceMethod(
            RequireMethod(module, "StardewValley.Network.LidgrenServer", "initialize", 0),
            ImportHook(module, nameof(HeadlessHooks.OnLidgrenInitialize)),
            Array.Empty<int>(),
            includeThis: true,
            returnsValue: false);
        count++;

        // 5. Void Prefix: Game1.exitEvent(object, EventArgs)
        InsertVoidPrefix(
            RequireMethod(module, "StardewValley.Game1", "exitEvent", 2),
            ImportHook(module, nameof(HeadlessHooks.OnExitEvent)),
            includeThis: false);
        count++;

        // 6. Void Prefix: SaveGameMenu.update(GameTime)
        InsertVoidPrefix(
            RequireMethod(module, "StardewValley.Menus.SaveGameMenu", "update", 1),
            ImportHook(module, nameof(HeadlessHooks.OnSaveGameMenuUpdate)),
            includeThis: true);
        count++;

        // 7. Guard Prefix: GameServer.processIncomingMessage(IncomingMessage)
        InsertGuardPrefix(
            RequireMethod(module, "StardewValley.Network.GameServer", "processIncomingMessage", 1),
            ImportHook(module, nameof(HeadlessHooks.OnProcessIncomingMessage)),
            new[] { 0 });
        count++;

        // 8. Guard Prefix: DedicatedServer.HostSleepInBed()
        InsertGuardPrefix(
            RequireMethod(module, "StardewValley.Network.Dedicated.DedicatedServer", "HostSleepInBed", 0),
            ImportHook(module, nameof(HeadlessHooks.OnHostSleepInBed)),
            Array.Empty<int>());
        count++;

        // 9. Guard Prefix: GameServer.checkFarmhandRequest(string, string, NetFarmerRoot, Action<OutgoingMessage>, Action)
        InsertGuardPrefix(
            RequireMethod(module, "StardewValley.Network.GameServer", "checkFarmhandRequest", 5),
            ImportHook(module, nameof(HeadlessHooks.OnCheckFarmhandRequest)),
            new[] { 0, 1, 2, 3 });
        count++;

        // 10. Void Postfix: DedicatedServer.Tick()
        InsertVoidPostfix(
            RequireMethod(module, "StardewValley.Network.Dedicated.DedicatedServer", "Tick", 0),
            ImportHook(module, nameof(HeadlessHooks.OnDedicatedTick)),
            Array.Empty<int>());
        count++;

        // 11. Void Postfix: GameServer.sendServerIntroduction(long)
        InsertVoidPostfix(
            RequireMethod(module, "StardewValley.Network.GameServer", "sendServerIntroduction", 1),
            ImportHook(module, nameof(HeadlessHooks.OnSendServerIntroduction)),
            new[] { 0 });
        count++;

        return count;
    }

    private static MethodDefinition RequireMethod(ModuleDefinition module, string typeFullName, string methodName, int paramCount)
    {
        var type = module.GetType(typeFullName)
            ?? throw new TypeLoadException($"内存 IL 织入失败：未找到类型 {typeFullName}");
        var method = type.Methods.FirstOrDefault(m => m.Name == methodName && m.Parameters.Count == paramCount)
            ?? throw new MissingMethodException($"内存 IL 织入失败：未找到方法 {typeFullName}::{methodName} (参数数={paramCount})");
        if (!method.HasBody)
        {
            throw new InvalidOperationException($"内存 IL 织入失败：目标方法 {typeFullName}::{methodName} 无方法体。");
        }
        return method;
    }

    private static MethodReference ImportHook(ModuleDefinition module, string hookMethodName)
    {
        var methodInfo = typeof(HeadlessHooks).GetMethod(hookMethodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(HeadlessHooks).FullName, hookMethodName);
        return module.ImportReference(methodInfo);
    }

    private static void ReplaceMethod(
        MethodDefinition target,
        MethodReference hook,
        int[] paramIndices,
        bool includeThis,
        bool returnsValue)
    {
        var body = target.Body;
        body.Instructions.Clear();
        body.ExceptionHandlers.Clear();
        body.Variables.Clear();
        body.InitLocals = false;

        var il = body.GetILProcessor();
        if (includeThis)
        {
            il.Append(il.Create(OpCodes.Ldarg_0));
        }
        foreach (int idx in paramIndices)
        {
            il.Append(il.Create(OpCodes.Ldarg, target.Parameters[idx]));
        }
        il.Append(il.Create(OpCodes.Call, hook));
        il.Append(il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    private static void InsertVoidPrefix(MethodDefinition target, MethodReference hook, bool includeThis)
    {
        var body = target.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var first = body.Instructions[0];

        if (includeThis)
        {
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        }
        il.InsertBefore(first, il.Create(OpCodes.Call, hook));
        body.OptimizeMacros();
    }

    private static void InsertGuardPrefix(MethodDefinition target, MethodReference hook, int[] paramIndices)
    {
        var body = target.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var first = body.Instructions[0];

        foreach (int idx in paramIndices)
        {
            il.InsertBefore(first, il.Create(OpCodes.Ldarg, target.Parameters[idx]));
        }
        il.InsertBefore(first, il.Create(OpCodes.Call, hook));
        il.InsertBefore(first, il.Create(OpCodes.Brtrue, first));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    private static void InsertVoidPostfix(MethodDefinition target, MethodReference hook, int[] paramIndices)
    {
        var body = target.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();

        // 就地改写每条原始 ret 指令，确保原有分支目标与异常处理边界自动落到 Postfix 调用上
        var returns = body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
        foreach (var ret in returns)
        {
            Instruction cursor = ret;
            if (paramIndices.Length > 0)
            {
                ret.OpCode = OpCodes.Ldarg;
                ret.Operand = target.Parameters[paramIndices[0]];
                for (int i = 1; i < paramIndices.Length; i++)
                {
                    var loadNext = il.Create(OpCodes.Ldarg, target.Parameters[paramIndices[i]]);
                    il.InsertAfter(cursor, loadNext);
                    cursor = loadNext;
                }
                var callInstr = il.Create(OpCodes.Call, hook);
                il.InsertAfter(cursor, callInstr);
                cursor = callInstr;
            }
            else
            {
                ret.OpCode = OpCodes.Call;
                ret.Operand = hook;
            }
            il.InsertAfter(cursor, il.Create(OpCodes.Ret));
        }
        body.OptimizeMacros();
    }
}
