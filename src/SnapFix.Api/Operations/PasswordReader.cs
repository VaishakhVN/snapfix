using System.Text;

namespace SnapFix.Api.Operations;

/// <summary>Where an admin command gets a password. Never from an argument or the environment, which others can read.</summary>
public interface IPasswordReader
{
    /// <summary>The password, or null if none was given or the two entries differ.</summary>
    string? Read(string prompt);
}

/// <summary>
/// Hidden entry, typed twice, at a terminal; otherwise one line from standard input, for a script that pipes it in. Prompts
/// go to standard error, so that standard output holds only the result.
/// </summary>
public sealed class ConsolePasswordReader : IPasswordReader
{
    public string? Read(string prompt)
    {
        if (Console.IsInputRedirected)
        {
            return Console.In.ReadLine();
        }

        Console.Error.Write($"{prompt}: ");
        var first = ReadHidden(() => Console.ReadKey(intercept: true));
        Console.Error.WriteLine();
        Console.Error.Write($"{prompt} again: ");
        var second = ReadHidden(() => Console.ReadKey(intercept: true));
        Console.Error.WriteLine();
        return first == second ? first : null;
    }

    /// <summary>Reads keys up to Enter without showing them. Backspace removes the last character; other control keys are ignored.</summary>
    public static string ReadHidden(Func<ConsoleKeyInfo> nextKey)
    {
        var password = new StringBuilder();
        while (true)
        {
            var key = nextKey();
            if (key.Key == ConsoleKey.Enter)
            {
                return password.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0)
                {
                    password.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }
    }
}
