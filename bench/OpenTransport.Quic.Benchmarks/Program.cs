// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Runtime.Versioning;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;

// System.Net.Quic is annotated for these three platforms, and the benchmarks run on them
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]
[assembly: SupportedOSPlatform("windows")]

namespace OpenTransport.Benchmarks;

/// <summary>
/// Entry point of the benchmarks (docs/design/benchmarks.md). Rows run in this process, so the libraries of one comparison share the
/// process, the machine and the msquic library; results are only valid on a quiet host (the document says what that means).
///   dotnet run -c Release --project bench/OpenTransport.Quic.Benchmarks -- --filter "*QuicBenchmarks*"
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        IConfig config = ManualConfig
            .CreateEmpty()
            .AddJob(
                Job.Default.WithToolchain(InProcessEmitToolchain.Instance)
                    .WithWarmupCount(3)
                    .WithIterationCount(10)
                    .WithLaunchCount(1)
            )
            .AddColumnProvider(DefaultColumnProviders.Instance)
            .AddDiagnoser(MemoryDiagnoser.Default, ExceptionDiagnoser.Default)
            .AddExporter(MarkdownExporter.GitHub)
            .AddExporter(JsonExporter.Brief)
            .AddLogger(BenchmarkDotNet.Loggers.ConsoleLogger.Default);
        _ = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
        return 0;
    }
}
