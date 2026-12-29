// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using EricksonLopez.Processes.Showcase.Levels;

namespace EricksonLopez.Processes.Showcase;

public static class Program
{
    private static readonly ILevel[] Levels =
    [
        new Level00_Conceptual(),
        new Level01_QuickStart(),
        new Level02_FullConfiguration(),
        new Level03_RealWorldUseCases(),
        new Level04_AdvancedIntegration(),
        new Level05_ProcessingAndConcurrency(),
        new Level06_ErrorHandlingAndRecovery(),
        new Level07_ScalabilityAndPerformance(),
        new Level08_Customization(),
        new Level09_ExtensionsAndStorage(),
        new Level10_EnterpriseArchitecture(),
        new Level11_ComprehensiveApiCoverage()
    ];

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        PrintHeader();

        var runAll = args.Any(static a =>
            string.Equals(a, "--all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-a", StringComparison.OrdinalIgnoreCase));

        var specificLevelArg = args.FirstOrDefault(static a =>
            a.StartsWith("--level=", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("-l=", StringComparison.OrdinalIgnoreCase));

        try
        {
            if (specificLevelArg is not null)
            {
                var target = specificLevelArg.Split('=', 2)[1];
                return await RunSpecificLevelAsync(target);
            }

            if (runAll || Console.IsInputRedirected)
            {
                await RunAllLevelsAsync();
                return 0;
            }

            await RunInteractiveMenuAsync();
            return 0;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\n[FATAL ERROR] Showcase execution failed: {ex}");
            Console.ResetColor();
            return 1;
        }
    }

    private static void PrintHeader()
    {
        if (!Console.IsOutputRedirected)
        {
            Console.Clear();
        }

        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine("""
            ================================================================================
             ERICKSONLOPEZ.PROCESSES SHOWCASE (Levels 00 - 11)
             Official Executable Reference | .NET 10 | Native AOT Ready | Zero Reflection
            ================================================================================
            """);
        Console.ResetColor();
    }

    private static async Task RunAllLevelsAsync()
    {
        var totalSw = Stopwatch.StartNew();
        Console.WriteLine($"\n>>> Executing all {Levels.Length} progressive showcase levels...\n");

        foreach (var level in Levels)
        {
            var levelSw = Stopwatch.StartNew();
            await level.RunAsync();
            levelSw.Stop();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[PASS] Level {level.LevelNumber:D2}: {level.Title} ({levelSw.ElapsedMilliseconds} ms)\n");
            Console.ResetColor();
        }

        totalSw.Stop();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("================================================================================");
        Console.WriteLine($" ALL {Levels.Length} SHOWCASE LEVELS PASSED IN {totalSw.ElapsedMilliseconds} ms");
        Console.WriteLine("================================================================================");
        Console.ResetColor();
    }

    private static async Task<int> RunSpecificLevelAsync(string target)
    {
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            var match = Levels.FirstOrDefault(l => l.LevelNumber == number);
            if (match is not null)
            {
                var sw = Stopwatch.StartNew();
                await match.RunAsync();
                sw.Stop();
                Console.WriteLine($"\n[PASS] Level {match.LevelNumber:D2}: {match.Title} ({sw.ElapsedMilliseconds} ms)");
                return 0;
            }
        }

        Console.WriteLine($"Unknown level: '{target}'. Valid levels: 0 through {Levels.Length - 1}.");
        return 1;
    }

    private static async Task RunInteractiveMenuAsync()
    {
        while (true)
        {
            Console.WriteLine("\nSelect a level to execute:");
            foreach (var level in Levels)
            {
                Console.WriteLine($" [{level.LevelNumber,2}] Level {level.LevelNumber:D2}: {level.Title}");
            }

            Console.WriteLine(" [A]  Run All Levels");
            Console.WriteLine(" [Q]  Quit");
            Console.Write("\nEnter choice: ");

            var input = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(input) || string.Equals(input, "Q", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(input, "A", StringComparison.OrdinalIgnoreCase))
            {
                await RunAllLevelsAsync();
                continue;
            }

            await RunSpecificLevelAsync(input);
        }
    }
}
