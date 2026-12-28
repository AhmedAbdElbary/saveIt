using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Web.Http;

/// <summary>Trusted server-side single-owner configuration options; never populated from client input.</summary>
internal sealed class TrustedOwnershipOptions
{
    public const string SectionName = "TrustedOwnership";
    public const string DefaultOwnerId = "internal-owner";

    public string OwnerId { get; set; } = DefaultOwnerId;
}

/// <summary>Validated immutable trusted owner identity resolved at host startup.</summary>
public sealed class TrustedOwnerContext
{
    internal TrustedOwnerContext(string ownerId)
    {
        var validation = new NameValidator().Validate(ownerId, $"{TrustedOwnershipOptions.SectionName}:OwnerId");
        if (!validation.IsSuccess || string.IsNullOrEmpty(validation.Value))
        {
            throw new InvalidOperationException(
                validation.Errors.FirstOrDefault()?.Reason ?? "Trusted owner identifier is invalid.");
        }

        OwnerId = validation.Value;
    }

    /// <summary>Normalized trusted internal owner identifier for durable job and usage attribution.</summary>
    public string OwnerId { get; }
}

/// <summary>Signals that durable persistence is currently unavailable so the boundary maps it to HTTP 503.</summary>
public sealed class PersistenceUnavailableException : Exception
{
    public PersistenceUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
