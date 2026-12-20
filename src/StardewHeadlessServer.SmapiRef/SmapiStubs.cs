using System;
using System.Collections.Generic;
using StardewModdingAPI.Events;

namespace StardewModdingAPI
{
    /// <summary>
    /// SMAPI 日志级别枚举存根。
    /// </summary>
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
        Alert = 5
    }

    /// <summary>
    /// SMAPI 日志监视器接口存根。
    /// </summary>
    public interface IMonitor
    {
        bool IsVerbose { get; }
        void Log(string message, LogLevel level = LogLevel.Trace);
        void LogOnce(string message, LogLevel level = LogLevel.Trace);
        void VerboseLog(string message);
    }

    /// <summary>
    /// SMAPI 控制台命令注册器接口存根（返回值须为 ICommandHelper）。
    /// </summary>
    public interface ICommandHelper
    {
        ICommandHelper Add(string name, string documentation, Action<string, string[]> callback);
    }

    /// <summary>
    /// SMAPI 已加载 Mod 信息接口存根。
    /// </summary>
    public interface IModInfo
    {
        IManifest Manifest { get; }
        bool IsContentPack { get; }
    }

    /// <summary>
    /// SMAPI Mod 注册表接口存根。
    /// </summary>
    public interface IModRegistry
    {
        IEnumerable<IModInfo> GetAll();
        IModInfo? Get(string uniqueID);
        bool IsLoaded(string uniqueID);
    }

    /// <summary>
    /// SMAPI Mod 辅助对象接口存根。
    /// </summary>
    public interface IModHelper
    {
        string DirectoryPath { get; }
        IModEvents Events { get; }
        ICommandHelper ConsoleCommands { get; }
        IModRegistry ModRegistry { get; }
    }

    /// <summary>
    /// SMAPI Mod 接口存根。
    /// </summary>
    public interface IMod
    {
        IModHelper Helper { get; }
        IMonitor Monitor { get; }
        IManifest ModManifest { get; }
        void Entry(IModHelper helper);
        object? GetApi();
        object? GetApi(IModInfo mod);
    }

    /// <summary>
    /// SMAPI Mod 基类存根。
    /// </summary>
    public abstract class Mod : IMod, IDisposable
    {
        public IModHelper Helper { get; internal set; } = null!;
        public IMonitor Monitor { get; internal set; } = null!;
        public IManifest ModManifest { get; internal set; } = null!;

        public abstract void Entry(IModHelper helper);

        public virtual object? GetApi() => null;

        public virtual object? GetApi(IModInfo mod) => null;

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
        }
    }
}

namespace StardewModdingAPI.Events
{
    /// <summary>GameLaunched 事件参数存根。</summary>
    public class GameLaunchedEventArgs : EventArgs
    {
    }

    /// <summary>SaveLoaded 事件参数存根。</summary>
    public class SaveLoadedEventArgs : EventArgs
    {
    }

    /// <summary>DayStarted 事件参数存根。</summary>
    public class DayStartedEventArgs : EventArgs
    {
    }

    /// <summary>UpdateTicked 事件参数存根。</summary>
    public class UpdateTickedEventArgs : EventArgs
    {
        public uint Ticks { get; }
        public bool IsOneSecond => IsMultipleOf(60);
        public bool IsMultipleOf(uint number) => number > 0 && Ticks % number == 0;
    }

    /// <summary>SMAPI 游戏循环事件接口存根。</summary>
    public interface IGameLoopEvents
    {
        event EventHandler<GameLaunchedEventArgs> GameLaunched;
        event EventHandler<UpdateTickedEventArgs> UpdateTicked;
        event EventHandler<SaveLoadedEventArgs> SaveLoaded;
        event EventHandler<DayStartedEventArgs> DayStarted;
    }

    /// <summary>SMAPI 事件集合接口存根。</summary>
    public interface IModEvents
    {
        IGameLoopEvents GameLoop { get; }
    }
}
