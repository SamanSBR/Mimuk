using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Identity;

namespace Mimuk.Web.Infrastructure;

public static class MarketplaceIdentity
{
    public static void AddMarketplaceIdentity(this IServiceCollection services, IHostEnvironment environment, string connectionString)
    {
        services.AddDbContext<MimukDbContext>(options => options.UseNpgsql(connectionString));
        services.AddDefaultIdentity<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                if (environment.IsDevelopment())
                {
                    options.Password.RequiredLength = 4;
                    options.Password.RequireDigit = false;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireUppercase = false;
                    options.Password.RequireNonAlphanumeric = false;
                    options.SignIn.RequireConfirmedAccount = false;
                }
                else options.Password.RequiredLength = 12;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<MimukDbContext>();
    }
}
