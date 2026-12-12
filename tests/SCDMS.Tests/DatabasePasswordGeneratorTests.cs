using Scdms.Services;

namespace Scdms.Tests;

public sealed class DatabasePasswordGeneratorTests
{
    [Fact]
    public void Create_generates_the_configured_length_without_look_alike_characters()
    {
        string password = DatabasePasswordGenerator.Create();

        Assert.Equal(DatabasePasswordGenerator.PasswordLength, password.Length);
        Assert.DoesNotContain(password, character => character is '0' or 'O' or '1' or 'l' or 'I');
        Assert.All(password, character => Assert.True(char.IsAsciiLetterOrDigit(character)));
    }

    [Fact]
    public void Create_never_repeats_itself()
    {
        HashSet<string> generated = [];
        for (int index = 0; index < 250; index++)
        {
            Assert.True(generated.Add(DatabasePasswordGenerator.Create()));
        }
    }
}
