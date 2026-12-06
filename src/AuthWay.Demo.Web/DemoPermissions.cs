namespace Kododo.AuthWay.Demo.Web;

/// <summary>The permissions of the demo application.</summary>
public static class DemoPermissions
{
    [PermissionGroup("Orders")]
    public static class Orders
    {
        [Permission("See orders")]
        public const string View = "orders.view";

        [Permission("Edit orders", Description = "Also cancel them.")]
        public const string Edit = "orders.edit";
    }

    [PermissionGroup("Users")]
    public static class Users
    {
        [Permission("Sign in as another user", Description = "For 30 minutes, with a reason.")]
        public const string Impersonate = "users.impersonate";
    }

    [PermissionGroup("Invoices")]
    public static class Invoices
    {
        [Permission("See invoices")]
        public const string View = "invoices.view";

        [Permission("Approve invoices")]
        public const string Approve = "invoices.approve";
    }
}
