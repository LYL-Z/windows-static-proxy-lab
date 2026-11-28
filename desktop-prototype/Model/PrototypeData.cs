using System;
using System.Collections.Generic;

namespace Cab.Direction.Model
{
    /// <summary>
    /// PROTO DATA.
    ///
    /// These are hand-written fixtures that follow the shape of the real contract
    /// (IDiagnosisRunner / DiagnosisEvidence). They are NOT measurements and the UI
    /// labels them as prototype data in every rendered frame. Swap in a real
    /// IDiagnosisRunner and the same HealthModel.FromItems reduction drives the visuals.
    /// </summary>
    public static class PrototypeData
    {
        public static IReadOnlyList<CheckItem> Concluded() => new List<CheckItem>
        {
            Item("software-env", "软件环境", Status.Pass, 412, "版本与签名一致", 1, 1, 0, 0, ""),
            Item("system-proxy", "系统代理与路由", Status.Pass, 38, "系统代理指向本机引擎", 1, 1, 0, 0, ""),
            Item("client-listen", "客户端与监听", Status.Pass, 126, "端口在监听，握手完成", 3, 3, 0, 0, ""),
            Item("reachability", "国内外可达性", Status.Warn, 1840, "6/8 目标可达，2 个超时", 8, 6, 2, 0, "timeout"),
            Item("ip-family", "IPv4 与 IPv6", Status.Pass, 96, "IPv4 直接连通", 2, 2, 0, 0, ""),
            Item("dns-doh", "DNS 与 DoH", Status.Pass, 604, "DoH 解析正常", 4, 4, 0, 0, ""),
            Item("udp-webrtc", "UDP 与 WebRTC", Status.Fail, 3210, "UDP 2019 无响应", 6, 1, 5, 0, "udp-blocked"),
            Item("transfer", "上传与下载", Status.Warn, 2450, "下行正常，上行偏低", 5, 3, 2, 0, "throughput"),
            Item("performance", "网络性能", Status.Unsupported, 0, "本机缺少采样器，未测", 0, 0, 0, 0, "no-sampler"),
            Item("config-recovery", "配置完整性与恢复器", Status.Skipped, 0, "本轮取消，未执行", 0, 0, 0, 0, "")
        };

        /// <summary>Mid-run: 6 concluded, 1 running, 3 pending — the state the brief asks for.</summary>
        public static IReadOnlyList<CheckItem> Running() => new List<CheckItem>
        {
            Item("software-env", "软件环境", Status.Pass, 398, "版本与签名一致", 1, 1, 0, 0, ""),
            Item("system-proxy", "系统代理与路由", Status.Pass, 41, "系统代理指向本机引擎", 1, 1, 0, 0, ""),
            Item("client-listen", "客户端与监听", Status.Pass, 133, "端口在监听，握手完成", 3, 3, 0, 0, ""),
            Item("reachability", "国内外可达性", Status.Warn, 1782, "6/8 目标可达，2 个超时", 8, 6, 2, 0, "timeout"),
            Item("ip-family", "IPv4 与 IPv6", Status.Fail, 2140, "IPv6 路由黑洞", 4, 1, 3, 0, "no-route"),
            Item("dns-doh", "DNS 与 DoH", Status.Unsupported, 0, "本机未配置 DoH，未测", 0, 0, 0, 0, "unsupported"),
            Item("udp-webrtc", "UDP 与 WebRTC", Status.Running, 640, "正在打点 2019", 3, 1, 2, 0, ""),
            Item("transfer", "上传与下载", Status.Pending, 0, "排队中", 0, 0, 0, 0, ""),
            Item("performance", "网络性能", Status.Pending, 0, "排队中", 0, 0, 0, 0, ""),
            Item("config-recovery", "配置完整性与恢复器", Status.Pending, 0, "排队中", 0, 0, 0, 0, "")
        };

        private static CheckItem Item(
            string id, string title, Status status, int ms, string summary,
            int samples, int ok, int bad, int stageMs, string errorClass) => new CheckItem
            {
                Id = id,
                Title = title,
                Status = status,
                DurationMs = ms,
                Summary = summary,
                Evidence = new Evidence
                {
                    Target = "example.invalid",
                    Path = "loopback → engine → egress",
                    Samples = samples,
                    Successes = ok,
                    Failures = bad,
                    StageMs = stageMs,
                    ErrorClass = errorClass,
                    MeasuredAt = "00:00:00"
                }
            };
    }
}
