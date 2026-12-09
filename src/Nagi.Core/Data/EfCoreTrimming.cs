namespace Nagi.Core.Data;

internal static class EfCoreTrimming
{
    internal const string ModelIsKept =
        "EF Core and Nagi.Core are not trimmed under TrimMode=partial, so the model's entity types and the members EF Core reaches by reflection are kept.";

    internal const string BuilderExpressionsAreKept =
        "EF Core model and migration builders take expression trees the compiler builds with anonymous types; Nagi.Core and EF Core are not trimmed under TrimMode=partial, so the members they reference are kept.";

    internal const string QueryExpressionsAreKept =
        "EF Core queries are expression trees the compiler builds with anonymous types and property setters; Nagi.Core and EF Core are not trimmed under TrimMode=partial, so the members they reference are kept.";
}
