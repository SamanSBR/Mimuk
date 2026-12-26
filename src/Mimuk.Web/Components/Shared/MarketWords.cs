namespace Mimuk.Web.Components.Shared;

public static class MarketWords
{
    public static string Category(string name) => ChatView.T(name, name switch
    {
        "Computers" => "رایانه", "Mobile phones" => "موبایل", "Consumer electronics" => "لوازم الکترونیکی",
        "Gaming" => "بازی", "Fashion" => "پوشاک", "Home and kitchen" => "خانه و آشپزخانه",
        "Books" => "کتاب", "Sports" => "ورزش", "Automotive" => "خودرو", "Collectibles" => "کلکسیونی",
        "Photography" => "عکاسی", "Tools" => "ابزار", _ => name
    });
    public static string Condition(string name) => ChatView.T(name, name switch
    {
        "Like new" => "در حد نو", "Very good" => "بسیار خوب", "Good" => "خوب",
        "Refurbished" => "بازسازی‌شده", "New" => "نو", "Used" => "کارکرده", _ => name
    });
}
