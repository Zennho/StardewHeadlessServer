using System;
using Microsoft.Xna.Framework;
using StardewValley;

namespace StardewHeadlessServer;

/// <summary>
/// 无头游戏宿主（继承官方 GameRunner，彻底关闭渲染并委托共享状态机控制器托管生命周期）。
/// </summary>
public sealed class HeadlessGameRunner : GameRunner
{
    private readonly HeadlessSessionController _controller = new();

    /// <summary>
    /// 构造无头 GameRunner（关闭后台休眠节流并隐藏光标）。
    /// </summary>
    public HeadlessGameRunner()
    {
        InactiveSleepTime = TimeSpan.Zero;
        IsMouseVisible = false;
        IsFixedTimeStep = true;
    }

    protected override void Initialize()
    {
        base.Initialize();
        if (Game1.graphics != null)
        {
            Game1.graphics.SynchronizeWithVerticalRetrace = false;
        }
    }

    /// <summary>彻底跳过渲染流程（零 GPU 绘制、零 SwapBuffers）。</summary>
    protected override bool BeginDraw() => false;

    /// <summary>空 Draw 实现。</summary>
    protected override void Draw(GameTime gameTime)
    {
    }

    protected override void Update(GameTime gameTime)
    {
        try
        {
            base.Update(gameTime);
            _controller.Tick(canStartBoot: shouldLoadContent && Game1.game1 != null);
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogError($"主循环异常: {ex}");
            throw;
        }
    }
}
