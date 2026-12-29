// Run from the repository root in a Windows Developer Command Prompt:
// csc /nologo /main:RegressionTests /out:tests\RegressionTests.exe src\Program.cs tests\RegressionTests.cs
// tests\RegressionTests.exe
using System;
using AutoTyperApp;

internal static class RegressionTests
{
    private static void CheckLines(string input, string expected)
    {
        string normalized = TextRules.NormalizeNewlines(input);
        string editor = TextRules.ToEditorText(input);
        if (normalized != expected || editor != expected.Replace("\n", Environment.NewLine) ||
            TextRules.NormalizeNewlines(editor) != expected)
            throw new Exception("Newline round trip failed for " + BitConverter.ToString(
                System.Text.Encoding.UTF8.GetBytes(input)));
    }

    private static void CheckComment(string line, bool remove)
    {
        if (TextRules.IsHanComment(line) != remove)
            throw new Exception("Unexpected comment decision for " + line);
    }

    // No window, clipboard access or synthesized keystrokes are needed.
    private static void Main()
    {
        CheckLines("", "");
        CheckLines("a\rb", "a\nb");
        CheckLines("a\r\nb", "a\nb");
        CheckLines("a\nb", "a\nb");
        CheckLines("a\r\rb", "a\n\nb");
        CheckLines("a\r\nb\rc\nd\r", "a\nb\nc\nd\n");

        CheckComment("# caf\u00e9", false);
        CheckComment("# \u03bb \u2014 \U0001f600", false);
        CheckComment("# ASCII", false);
        CheckComment("echo ok # \u4e2d\u6587", false);
        CheckComment("\u4e2d\u6587", false);
        CheckComment("\t # \u4e2d\u6587", true);
        CheckComment("# \U00020000", true);
        CheckComment("# \U0001f600\u4e2d", true);
        Console.WriteLine("Newline and comment checks passed.");
    }
}
