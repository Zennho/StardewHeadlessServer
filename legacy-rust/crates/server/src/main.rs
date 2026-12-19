//! `stardew-server` 命令行入口（M1 独立无头服务器 + 透明抓包解码代理 + 离线解码器）。

mod proxy;
mod server_app;

use std::net::SocketAddr;
use std::path::PathBuf;

use anyhow::{Context, Result};
use clap::{Parser, Subcommand, ValueEnum};
use protocol::{decode_lidgren_frames, decode_summary, Direction, MessageType, RawGameMessage};
use tracing_subscriber::EnvFilter;

#[derive(Debug, Parser)]
#[command(name = "stardew-server", version, about = "《星露谷物语》1.6.15 纯 Rust 独立无头服务器（M1）与协议解码工具")]
struct Cli {
    #[command(subcommand)]
    command: Commands,
}

#[derive(Debug, Subcommand)]
enum Commands {
    /// 启动 M2 独立无头服务器（支持多人进服、移动/外观同步、传送与聊天）
    Run {
        /// UDP 监听地址与端口
        #[arg(long, default_value = "0.0.0.0:24642")]
        bind: SocketAddr,
        /// 发现响应返回的服务器名
        #[arg(long, default_value = protocol::SERVER_NAME)]
        server_name: String,
        /// 农场名称
        #[arg(long, default_value = "Stardew")]
        farm_name: String,
        /// 游戏年份（用于 availableFarmhands 与 NetWorldState）
        #[arg(long, default_value_t = 1)]
        year: i32,
        /// 游戏季节索引（0=春, 1=夏, 2=秋, 3=冬）
        #[arg(long, default_value_t = 0)]
        season: i32,
        /// 当月天数（1..=28）
        #[arg(long, default_value_t = 1)]
        day: i32,
        /// 预设可用农夫槽位数量（0..=7；设为 0 时等价于 M1 空列表模式）
        #[arg(long, default_value_t = 4)]
        farmhands: usize,
        /// 将预设农夫标记为已定制（跳过客户端捏人界面直接进入农场）
        #[arg(long)]
        precustomized: bool,
        /// 每个游戏 10 分钟对应的现实毫秒数（原版默认 7000）
        #[arg(long, default_value_t = 7000)]
        ten_minute_ms: u64,
        /// 存档目录路径（启用后过夜、!save 和 Ctrl+C 自动原子存盘，重启自动读档）
        #[arg(long)]
        save_dir: Option<PathBuf>,
        /// 管理员玩家 ID 列表（可重复传入或用逗号分隔，如 --admin 1001 --admin 1002）
        #[arg(long = "admin", value_delimiter = ',')]
        admins: Vec<i64>,
        /// 建连后先发送的 connectionMessage 本地化 key（可选，如 Strings\UI:Client_WaitForHostLoad）
        #[arg(long)]
        wait_message: Option<String>,
        /// 从文件注入真实抓包获得的 availableFarmhands 二进制载荷（覆盖默认生成逻辑）
        #[arg(long)]
        farmhands_fixture: Option<PathBuf>,
        /// 仅打印消息而不在收到 msg 2 后重发 msg 9（仅在 fixture 模式下生效）
        #[arg(long)]
        no_reoffer: bool,
    },
    /// 启动透明 UDP 协议代理与实时解码器
    Proxy {
        /// 代理本地监听地址（客户端连接此地址）
        #[arg(long, default_value = "127.0.0.1:24643")]
        listen: SocketAddr,
        /// 上游原版星露谷主机 UDP 地址
        #[arg(long, default_value = "127.0.0.1:24642")]
        upstream: SocketAddr,
        /// 可选：将解码后的游戏消息原始帧落盘到指定目录
        #[arg(long)]
        dump_dir: Option<PathBuf>,
    },
    /// 离线解码原始游戏消息帧或 Lidgren 业务载荷文件
    Decode {
        /// 二进制文件路径
        path: PathBuf,
        /// 消息方向（影响不对称消息 msg 2 的解析方式）
        #[arg(long, value_enum, default_value_t = CliDirection::S2c)]
        direction: CliDirection,
        /// 输入为整段 Lidgren 业务载荷（含可能的 0x7F LZ4 压缩头与多消息连续打包）
        #[arg(long)]
        lidgren: bool,
    },
}

#[derive(Debug, Clone, Copy, ValueEnum)]
enum CliDirection {
    C2s,
    S2c,
}

impl From<CliDirection> for Direction {
    fn from(v: CliDirection) -> Self {
        match v {
            CliDirection::C2s => Direction::C2S,
            CliDirection::S2c => Direction::S2C,
        }
    }
}

#[tokio::main]
async fn main() -> Result<()> {
    let filter = EnvFilter::try_from_default_env()
        .unwrap_or_else(|_| EnvFilter::new("info"));
    tracing_subscriber::fmt()
        .with_env_filter(filter)
        .with_target(false)
        .init();

    let cli = Cli::parse();
    match cli.command {
        Commands::Run {
            bind,
            server_name,
            farm_name,
            year,
            season,
            day,
            farmhands,
            precustomized,
            ten_minute_ms,
            save_dir,
            admins,
            wait_message,
            farmhands_fixture,
            no_reoffer,
        } => {
            let cfg = server_app::AppConfig {
                bind,
                server_name,
                farm_name,
                year,
                season,
                day,
                farmhands,
                precustomized,
                ten_minute_ms,
                save_dir,
                admins,
                wait_message,
                farmhands_fixture,
                reoffer_on_reject: !no_reoffer,
            };
            server_app::run_server(cfg).await?;
        }
        Commands::Proxy {
            listen,
            upstream,
            dump_dir,
        } => {
            proxy::run_proxy(listen, upstream, dump_dir).await?;
        }
        Commands::Decode {
            path,
            direction,
            lidgren,
        } => {
            let data = std::fs::read(&path)
                .with_context(|| format!("读取文件失败: {}", path.display()))?;
            let dir: Direction = direction.into();
            if lidgren {
                let frames = decode_lidgren_frames(&data)?;
                println!("共解出 {} 条消息:", frames.len());
                for (idx, frame) in frames.iter().enumerate() {
                    println!(
                        "  #{idx:02} [wire={}B lz4={}] {}",
                        frame.wire_len,
                        frame.was_compressed,
                        decode_summary(&frame.message, dir)
                    );
                }
            } else {
                // 尝试按完整 RawGameMessage 解码；若失败再提示
                let mut reader = netcode::NetReader::new(&data);
                let msg = RawGameMessage::decode(&mut reader)?;
                println!("{}", decode_summary(&msg, dir));
                if msg.kind() == Some(MessageType::PlayerIntroduction) {
                    match dir {
                        Direction::C2S => {
                            let p = protocol::PlayerIntroductionC2S::decode(&msg.payload);
                            if let Ok((id, xml)) = p.extract_farmer_xml() {
                                println!("assignedLocalId={id}\nXML:\n{xml}");
                            }
                        }
                        Direction::S2C => {
                            let p = protocol::PlayerIntroductionS2C::decode(&msg.payload)?;
                            println!("userName={}", p.user_name);
                            if let Ok((id, xml)) = p.extract_farmer_xml() {
                                println!("assignedLocalId={id}\nXML:\n{xml}");
                            }
                        }
                    }
                }
            }
        }
    }
    Ok(())
}
