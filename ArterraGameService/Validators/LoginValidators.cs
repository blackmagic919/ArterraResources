using Arterra.Game.Schemas;
using System.Text.Json;
using Arterra.Game.Providers;
using FluentValidation;

namespace Arterra.Game.Validators;

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest> {
    public LoginRequestValidator(IEnumerable<IIdentityProvider> providers) {
        var names = providers.Select(provider => provider.Name).ToHashSet();
        RuleFor(x => x.Credential).Cascade(CascadeMode.Stop)
            .Must(value => value.ValueKind == JsonValueKind.Object)
            .WithMessage("credential must be an object.")
            .Must(value => value.EnumerateObject().Count() == 1)
            .WithMessage("credential must contain exactly one provider.")
            .Must(value => names.Contains(value.EnumerateObject().First().Name))
            .WithMessage("credential must contain a supported provider.");
    }
}

public sealed class OidcCredentialValidator : AbstractValidator<OidcCredential> {
    public OidcCredentialValidator() {
        RuleFor(x => x).Must(x => !string.IsNullOrEmpty(x.Code) != !string.IsNullOrEmpty(x.RefreshToken))
            .WithMessage("Supply either an authorization code or a refresh token.");
        When(x => !string.IsNullOrEmpty(x.Code), () => {
            RuleFor(x => x.Code).MaximumLength(4096);
            RuleFor(x => x.CodeVerifier).NotEmpty().Matches("^[A-Za-z0-9._~-]{43,128}$");
            RuleFor(x => x.Nonce).NotEmpty().Matches("^[A-Za-z0-9_-]{43}$");
            RuleFor(x => x.RedirectUri).NotEmpty().Must(value => Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.Scheme == "http" && uri.IsLoopback && uri.Port > 0
                && uri.AbsolutePath == "/callback" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0)
                .WithMessage("Use the desktop loopback callback.");
        });
        When(x => !string.IsNullOrEmpty(x.RefreshToken), () => {
            RuleFor(x => x.RefreshToken).MaximumLength(8192);
            RuleFor(x => x.Code).Empty();
            RuleFor(x => x.CodeVerifier).Empty();
            RuleFor(x => x.RedirectUri).Empty();
            RuleFor(x => x.Nonce).Empty();
        });
    }
}

public sealed class AnonymousCredentialValidator : AbstractValidator<AnonymousCredential> {
    public AnonymousCredentialValidator() {
        RuleFor(x => x.Secret).NotEmpty().Matches("^[A-Za-z0-9_-]{43}$");
    }
}
