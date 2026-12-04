using SnapFix.Api.Operations;

namespace SnapFix.UnitTests.Operations;

public sealed class PasswordReaderTests
{
    private static ConsoleKeyInfo Key(char character, ConsoleKey key) => new(character, key, false, false, false);

    private static string Type(params ConsoleKeyInfo[] keys)
    {
        var queue = new Queue<ConsoleKeyInfo>(keys);
        return ConsolePasswordReader.ReadHidden(queue.Dequeue);
    }

    [Fact]
    public void Reads_up_to_Enter() =>
        Assert.Equal("ab1", Type(Key('a', ConsoleKey.A), Key('b', ConsoleKey.B), Key('1', ConsoleKey.D1), Key('\r', ConsoleKey.Enter)));

    [Fact]
    public void Backspace_removes_the_last_character_and_nothing_before_the_start() =>
        Assert.Equal("b", Type(
            Key('\b', ConsoleKey.Backspace),
            Key('a', ConsoleKey.A),
            Key('\b', ConsoleKey.Backspace),
            Key('b', ConsoleKey.B),
            Key('\r', ConsoleKey.Enter)));

    [Fact]
    public void Other_control_keys_are_ignored() =>
        Assert.Equal("x", Type(Key('\t', ConsoleKey.Tab), Key('\0', ConsoleKey.LeftArrow), Key('x', ConsoleKey.X), Key('\r', ConsoleKey.Enter)));
}
