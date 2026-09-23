using FluentValidation;
using NetJournal.Search.Application;

namespace NetJournal.Search.Validators;

public class SearchQueryValidator : AbstractValidator<ArticleSearchQuery>
{
    public SearchQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");
    }
}

public class GetAllArticlesQueryValidator : AbstractValidator<GetAllArticlesQuery>
{
    public GetAllArticlesQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");
    }
}

public class ArticleSearchRequestValidator : AbstractValidator<ArticleSearchRequest>
{
    public ArticleSearchRequestValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");
    }
}

public class GetArticlesRequestValidator : AbstractValidator<GetArticlesRequest>
{
    public GetArticlesRequestValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");
    }
}

