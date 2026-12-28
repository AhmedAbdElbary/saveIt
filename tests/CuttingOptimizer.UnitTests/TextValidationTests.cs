using System.Text;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.UnitTests;

public class TextValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData("\u2003")]
    public void Both_validators_require_nonblank_text(string? value)
    {
        foreach (var validator in new TextValidator[] { new NameValidator(), new IdentifierValidator() })
        {
            var result = validator.Validate(value, "field");
            Assert.False(result.IsSuccess);
            Assert.Null(result.Value);
            Assert.Equal("field", Assert.Single(result.Errors).Field);
        }
    }

    [Theory]
    [InlineData(" \tSteel / (مسطح)  A\u2003", "Steel / (مسطح)  A")]
    [InlineData("钢材😀", "钢材😀")]
    [InlineData("123._-!@#", "123._-!@#")]
    [InlineData("A\0B\nC", "A\0B\nC")]
    [InlineData("e\u0301", "e\u0301")]
    public void Names_trim_only_edges_without_normalizing_or_filtering(string source, string expected)
    {
        var original = source;
        var result = new NameValidator().Validate(source, "name");
        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value);
        Assert.Equal(original, source);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Name_limit_counts_scalars_after_trimming_not_utf16_or_graphemes()
    {
        var validator = new NameValidator();
        foreach (var scalar in new[] { "a", "😀", "\u0301" })
        {
            Assert.True(validator.Validate($" \t{string.Concat(Enumerable.Repeat(scalar, 128))}\n", "name").IsSuccess);
            Assert.False(validator.Validate(string.Concat(Enumerable.Repeat(scalar, 129)), "name").IsSuccess);
        }

        Assert.True(validator.Validate(string.Concat(Enumerable.Repeat("e\u0301", 64)), "name").IsSuccess);
        Assert.False(validator.Validate(string.Concat(Enumerable.Repeat("e\u0301", 65)), "name").IsSuccess);
    }

    [Theory]
    [InlineData("AazZ09._-")]
    [InlineData("123")]
    [InlineData("._-")]
    public void Identifiers_accept_the_approved_ascii_grammar(string value)
    {
        Assert.Equal(value, new IdentifierValidator().Validate(value, "id").Value);
    }

    [Theory]
    [InlineData(" a")]
    [InlineData("a ")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("(a)")]
    [InlineData("é")]
    [InlineData("😀")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void Identifiers_are_not_trimmed_and_reject_non_grammar_characters(string value)
    {
        Assert.False(new IdentifierValidator().Validate(value, "id").IsSuccess);
    }

    [Fact]
    public void Identifier_limit_is_inclusive()
    {
        Assert.True(new IdentifierValidator().Validate(new string('a', 64), "id").IsSuccess);
        Assert.False(new IdentifierValidator().Validate(new string('a', 65), "id").IsSuccess);
    }

    [Fact]
    public void Malformed_utf16_is_rejected_without_replacement()
    {
        foreach (var value in new[] { "\ud800", "\udc00", "A\ud800B", "A\udc00B", "\ud800\ud800" })
        {
            Assert.False(new NameValidator().Validate(value, "name").IsSuccess);
            Assert.False(new IdentifierValidator().Validate(value, "id").IsSuccess);
        }
    }

    [Fact]
    public void Template_method_shares_required_and_scalar_checks_with_variations()
    {
        var validator = new ExampleValidator();
        Assert.False(validator.Validate(null, "test").IsSuccess);
        Assert.Equal("😀", validator.Validate(" 😀 ", "test").Value);
        Assert.False(validator.Validate("😀😀", "test").IsSuccess);
        Assert.False(validator.Validate("x", "test").IsSuccess);
    }

    [Fact]
    public void Results_enforce_success_or_errors_and_snapshot_failure_notifications()
    {
        var errors = new List<ValidationError> { new("field", "reason") };
        var result = CreationResult<string>.Failure(errors);
        errors.Clear();
        Assert.Null(result.Value);
        Assert.False(result.IsSuccess);
        Assert.Equal(new ValidationError("field", "reason"), Assert.Single(result.Errors));
        Assert.Throws<NotSupportedException>(() => ((IList<ValidationError>)result.Errors).Clear());
        Assert.Throws<ArgumentNullException>(() => CreationResult<string>.Success(null!));
        Assert.Throws<ArgumentNullException>(() => CreationResult<string>.Failure(null!));
        Assert.Throws<ArgumentException>(() => CreationResult<string>.Failure([]));
        Assert.Throws<ArgumentException>(() => CreationResult<string>.Failure([null!]));
        var success = CreationResult<string>.Success("value");
        Assert.True(success.IsSuccess);
        Assert.Empty(success.Errors);
    }

    private sealed class ExampleValidator : TextValidator
    {
        protected override int MaximumScalarCount
        {
            get
            {
                return 1;
            }
        }

        protected override string Normalize(string value)
        {
            return value.Trim();
        }

        protected override bool IsAllowed(Rune scalar)
        {
            return scalar.Value == 0x1F600;
        }
    }
}
