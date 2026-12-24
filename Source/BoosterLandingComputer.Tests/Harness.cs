using System;
using System.Collections.Generic;

namespace BoosterLandingComputer.Tests
{
    // A test runner small enough to read in one sitting.
    //
    // No NUnit, no xUnit: the thing being tested is four files of plain C#, and a dependency
    // that has to be restored from a network is a dependency that will one day stop the tests
    // running on a machine that could otherwise build the mod.
    public static class Harness
    {
        private static readonly List<string> Failures = new List<string>();
        private static int checks;
        private static int tests;
        private static string current = "";

        public static void Test(string name, Action body)
        {
            tests++;
            current = name;
            try
            {
                body();
                Console.WriteLine("  ok    " + name);
            }
            catch (Exception e)
            {
                Failures.Add(name + ": " + e.Message);
                Console.WriteLine("  FAIL  " + name);
                Console.WriteLine("        " + e.Message);
            }
        }

        public static void Section(string name)
        {
            Console.WriteLine();
            Console.WriteLine(name);
        }

        public static void IsTrue(bool condition, string what)
        {
            checks++;
            if (!condition) throw new Exception("expected true: " + what);
        }

        public static void IsFalse(bool condition, string what)
        {
            checks++;
            if (condition) throw new Exception("expected false: " + what);
        }

        public static void AreEqual(object expected, object actual, string what)
        {
            checks++;
            if (!Equals(expected, actual))
            {
                throw new Exception(what + ": expected <" + Describe(expected)
                    + ">, got <" + Describe(actual) + ">");
            }
        }

        public static void AreClose(double expected, double actual, double tolerance, string what)
        {
            checks++;
            if (double.IsNaN(actual) || Math.Abs(expected - actual) > tolerance)
            {
                throw new Exception(what + ": expected " + expected.ToString("G6")
                    + " +/- " + tolerance.ToString("G3") + ", got " + actual.ToString("G6"));
            }
        }

        public static void Contains(string haystack, string needle, string what)
        {
            checks++;
            if (haystack == null || haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new Exception(what + ": expected text containing <" + needle
                    + ">, got <" + haystack + ">");
            }
        }

        private static string Describe(object value)
        {
            return value == null ? "null" : value.ToString();
        }

        public static int Report()
        {
            Console.WriteLine();
            Console.WriteLine(new string('-', 60));
            if (Failures.Count == 0)
            {
                Console.WriteLine($"PASS: {tests} tests, {checks} checks.");
                return 0;
            }

            Console.WriteLine($"FAIL: {Failures.Count} of {tests} tests failed.");
            for (int i = 0; i < Failures.Count; i++) Console.WriteLine("  - " + Failures[i]);
            return 1;
        }
    }
}
