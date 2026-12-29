// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;

namespace EricksonLopez.Processes.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
            return;
        }

        BenchmarkRunner.Run<ProcessBenchmarks>();
        BenchmarkRunner.Run<ExtendedProcessBenchmarks>();
    }
}
