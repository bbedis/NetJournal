using FluentValidation;
using NetJournal.Market.Application;

namespace NetJournal.Market.Validators;

// Validators bind the HTTP request DTOs, never the commands (invariant I2 — commands and
// queries are not endpoint parameters). One validator per DTO instead of one per command:
// the create and update rules are identical, and the route supplies the Id.

public class ProviderRequestValidator : AbstractValidator<ProviderRequest>
{
    public ProviderRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.BaseUrl).NotEmpty().MaximumLength(500);
        RuleFor(x => x.AuthHeader).MaximumLength(100);
        RuleFor(x => x.RatePerMin).GreaterThan(0).When(x => x.RatePerMin.HasValue);
        RuleFor(x => x.RatePerDay).GreaterThan(0).When(x => x.RatePerDay.HasValue);
        RuleFor(x => x.RatePerMonth).GreaterThan(0).When(x => x.RatePerMonth.HasValue);
    }
}

public class InstrumentRequestValidator : AbstractValidator<InstrumentRequest>
{
    public InstrumentRequestValidator()
    {
        RuleFor(x => x.Symbol).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Kind).NotEmpty().Must(k => k is "stock" or "index" or "commodity");
        RuleFor(x => x.Continent).MaximumLength(50);
        RuleFor(x => x.Country).MaximumLength(2);
        RuleFor(x => x.Currency).MaximumLength(10);
        RuleFor(x => x.ProviderId).NotEmpty();
        RuleFor(x => x.FetchFrequency).NotEmpty().Must(f => f is "daily" or "weekly");
    }
}