namespace Marketplace.Contracts.Events;

public static class Topics
{
    public const string Users = "identity.users";
    public const string Products = "catalog.products";
    public const string Orders = "orders.events";

    public static readonly string[] All = [Users, Products, Orders];
}
