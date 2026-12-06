using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Globalization;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Filters;
using TOP4HoneyChains.Web.Models.Email;
using TOP4HoneyChains.Web.Models.Identity;
using TOP4HoneyChains.Web.Services;
using TOP4HoneyChains.Web.Services.OrgModel;
using Microsoft.AspNetCore.Authorization;

namespace TOP4HoneyChains.Web
{
    // D-112: the application's services and request pipeline, moved unchanged out of Program.cs: the web site and create-test-set
    // (which runs the same application in memory, docs/KURULUM-TR.md B9) build the application the same way
    public static class AppSetup
    {
        public static RequestLocalizationOptions AddServices(WebApplicationBuilder builder)
        {

            builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));
            // Organization model (docs/ROLE-MODEL.md, P1). Features:OrgRoleModel = false keeps v1.0 behaviour.
            builder.Services.Configure<FeatureFlags>(builder.Configuration.GetSection("Features"));
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<AuditInterceptor>();
            builder.Services.AddDbContext<TOP4HoneyChainsContext>((sp, options) => options
                .UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
                .AddInterceptors(sp.GetRequiredService<AuditInterceptor>()));

            // Password rules (at least 10 characters, not the user name, not a common password) and the lockout; shared with
            // create-first-admin (D-98)
            builder.Services.AddAppIdentity();

            builder.Services.ConfigureApplicationCookie(options =>
            {
                options.AccessDeniedPath = "/Account/AccessDenied";
            });

            // D-94: English is written for the partners in British English: British dates ("21 November 2026"), not US ones
            var english = new CultureInfo("en");
            english.DateTimeFormat = (DateTimeFormatInfo)CultureInfo.GetCultureInfo("en-GB").DateTimeFormat.Clone();
            var supportedCultures = new[]
            {
                english,
                new CultureInfo("tr"),
                new CultureInfo("es"),
                new CultureInfo("pl"),
                new CultureInfo("lv")
            };

            builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
            builder.Services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<Microsoft.AspNetCore.Mvc.MvcOptions>, ConfigureLocalizedMvc>();

            var localizationOptions = new RequestLocalizationOptions
            {
                // D-51: Turkish is the default language; English is only the fallback for a missing translation
                DefaultRequestCulture = new RequestCulture("tr"),
                SupportedCultures = supportedCultures,
                SupportedUICultures = supportedCultures
            };

            localizationOptions.RequestCultureProviders = new IRequestCultureProvider[]
            {
                new QueryStringRequestCultureProvider(),
                new CookieRequestCultureProvider(),
                new AcceptLanguageHeaderRequestCultureProvider()
            };


            builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("SmtpSettings"));

            builder.Services.AddScoped<IEmailService, EmailService>();
            builder.Services.AddScoped<CcpIntegrityService>();
            builder.Services.AddMemoryCache();
            builder.Services.AddScoped<LandingStatsService>();
            builder.Services.AddScoped<AdminHomeService>();   // D-72: the admin home
            // D-86: the demo environment (Demo:Enabled, off on the live site). The guard starts first and refuses a real SMS provider
            // or a database without the demo marker.
            builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection("Demo"));
            builder.Services.AddSingleton<DemoMode>();
            builder.Services.AddHostedService<DemoGuard>();
            // D-73: warm the EF models, the first connections and the reference texts in the background after start-up
            builder.Services.AddHostedService<StartupWarmup>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.OrgModel.AuditReadable>();   // D-73: readable audit log
            // D-73: compress the static text assets (CSS, JavaScript, SVG). HTML pages stay uncompressed: they carry antiforgery
            // tokens next to user input (BREACH); IIS may compress them separately if the university IT enables it.
            builder.Services.AddResponseCompression(o =>
            {
                o.EnableForHttps = true;
                o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
                o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
                o.MimeTypes = new[] { "text/css", "text/javascript", "application/javascript", "image/svg+xml" };
            });
            builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
            builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
            builder.Services.AddScoped<LimitFormatter>();
            builder.Services.AddSingleton<RefText>();
            builder.Services.AddSingleton<Places>();
            builder.Services.AddSingleton<ParameterVideos>();   // the parameter videos of the Honey Story (outside git, Videos:Root)
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.OrgModel.Permissions>();
            builder.Services.AddScoped<MessageTranslator>();
            builder.Services.AddScoped<ICurrentOrg, CurrentOrg>();
            builder.Services.AddScoped<CcpResponsibilityService>();
            builder.Services.AddScoped<CcpPathService>();   // D-98
            builder.Services.AddScoped<BatchSampleService>();   // D-98
            builder.Services.AddScoped<OrgScope>();
            builder.Services.AddScoped<CustodyService>();
            builder.Services.AddScoped<LabService>();
            builder.Services.AddScoped<StorefrontService>();
            builder.Services.AddScoped<StorefrontPage>();
            builder.Services.AddScoped<MyWorkService>();
            builder.Services.AddScoped<PlantBatchService>();   // D-88: "New batch" of the processing or packing organization
            builder.Services.AddScoped<ConsumerFeedbackAccess>();   // shared by the feedback pages and the assistant
            builder.Services.AddScoped<BeekeeperLookup>();          // shared by the delivery form and the assistant
            builder.Services.AddScoped<IntakeAccess>();             // shared by the delivery page and the assistant's links
            builder.Services.AddScoped<ISmsSender, LoggingSmsSender>();
            // D-78 P1 (D78-SPEC 5): SMS through a provider chosen in Sms:Provider (Fake, Logging, Netgsm, IletiMerkezi), one-time codes.
            // The application refuses to start with an invalid SMS configuration (e.g. the fake provider in Production without Sms:AllowFake).
            builder.Services.Configure<TOP4HoneyChains.Web.Services.Messaging.SmsOptions>(builder.Configuration.GetSection("Sms"));
            {
                var sms = builder.Configuration.GetSection("Sms").Get<TOP4HoneyChains.Web.Services.Messaging.SmsOptions>() ?? new();
                var errors = sms.Validate(builder.Environment.IsDevelopment()).ToList();
                if (errors.Count > 0)
                    throw new InvalidOperationException("SMS configuration: " + string.Join(" ", errors));
            }
            builder.Services.AddSingleton(TimeProvider.System);
            // D-88: the key of the test phone page (/phone/{key}/{number}); only used while the fake provider is on, outside Production
            builder.Services.AddSingleton(new TOP4HoneyChains.Web.Services.Messaging.PhonePageKey(builder.Configuration["Sms:PhonePageKey"]));
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Messaging.FakeSmsStore>();
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Messaging.FakeSmsGateway>();
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Messaging.LoggingSmsGateway>();
            builder.Services.AddHttpClient<TOP4HoneyChains.Web.Services.Messaging.NetgsmSmsGateway>(c => c.Timeout = TimeSpan.FromSeconds(20));
            builder.Services.AddHttpClient<TOP4HoneyChains.Web.Services.Messaging.IletiMerkeziSmsGateway>(c => c.Timeout = TimeSpan.FromSeconds(20));
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Messaging.SmsGatewayFactory>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Messaging.IMessageService, TOP4HoneyChains.Web.Services.Messaging.MessageService>();
            builder.Services.AddHostedService<TOP4HoneyChains.Web.Services.Messaging.SmsStatusPoller>();
            // D-78 P1 (D78-SPEC 4.9): information notices; Notices:Enforce (default false) decides whether the gate blocks or only shows a banner
            builder.Services.Configure<NoticeOptions>(builder.Configuration.GetSection("Notices"));
            builder.Services.AddScoped<NoticeService>();
            builder.Services.AddScoped<AccountGateFilter>();
            builder.Services.AddScoped<CredentialService>();
            builder.Services.AddScoped<RegistrationService>();
            builder.Services.AddScoped<BeekeeperSignIn>();
            builder.Services.AddScoped<SealPoolService>();
            builder.Services.AddScoped<ContainerEmptyingService>();   // D-98: the seal check when a container is emptied into a batch
            builder.Services.AddScoped<CustodyIntakeService>();
            // D-98: honey types added from the forms ("Other") and merged by the platform administrator
            builder.Services.AddScoped<HoneyTypeCatalog>();
            builder.Services.AddScoped<DeliveryCorrectionService>();
            builder.Services.Configure<PublicNameOptions>(builder.Configuration.GetSection("PublicNames"));
            builder.Services.AddScoped<PublicNameService>();
            builder.Services.Configure<LabOptions>(builder.Configuration.GetSection("Lab"));
            builder.Services.AddScoped<LabCustodyService>();
            builder.Services.AddScoped<AuditWriter>();
            builder.Services.AddScoped<ManualRegistryVerifier>();
            builder.Services.AddScoped<IRegistryVerifier>(sp => sp.GetRequiredService<ManualRegistryVerifier>());
            builder.Services.AddScoped<IAuthorizationHandler, PanelUserHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, OrganizationAuthorizationHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, CcpAuthorizationHandler>();
            builder.Services.AddScoped<BeekeeperPortalService>();
            builder.Services.AddScoped<LotPriceReader>();
            builder.Services.AddScoped<EvidenceAccess>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.UiPreferences>();
            builder.Services.Configure<ComplianceOptions>(builder.Configuration.GetSection("Compliance"));
            // D-78 P5 (D-84): the retention job, off by default (Retention:ApplyEnabled, Retention:Schedule)
            builder.Services.Configure<RetentionOptions>(builder.Configuration.GetSection("Retention"));
            builder.Services.AddScoped<RetentionService>();
            builder.Services.AddHostedService<RetentionScheduler>();
            AddAssistant(builder);
            builder.Services.AddScoped<ComplianceService>();
            builder.Services.AddScoped<IAuthorizationHandler, TOP4HoneyChains.Web.Filters.BeekeeperSelfHandler>();
            // D-87: consumer accounts (Features:ConsumerAccounts) and the rate limits of sign-up, sign-in and feedback. The app does not resolve
            // forwarded headers (Cloudflare and IIS in front), so the limits are global ceilings plus per-account limits, never per address.
            builder.Services.Configure<ConsumerOptions>(builder.Configuration.GetSection("Consumers"));
            builder.Services.AddScoped<ConsumerService>();
            {
                static System.Threading.RateLimiting.FixedWindowRateLimiterOptions PerMinute(int permits) =>
                    new() { PermitLimit = Math.Max(1, permits), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };
                // the limits come from the options when a limiter is first created (the configuration is complete by then)
                static ConsumerOptions Limits(HttpContext ctx) => ctx.RequestServices.GetRequiredService<IOptionsMonitor<ConsumerOptions>>().CurrentValue;
                static TOP4HoneyChains.Web.Services.Assistant.AssistantOptions AssistantLimits(HttpContext ctx) =>
                    ctx.RequestServices.GetRequiredService<IOptionsMonitor<TOP4HoneyChains.Web.Services.Assistant.AssistantOptions>>().CurrentValue;
                static string AccountOf(HttpContext ctx) => ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
                builder.Services.AddRateLimiter(o =>
                {
                    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                    o.AddPolicy(TOP4HoneyChains.Web.Controllers.ConsumerController.RateSignUp,
                        ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("all", _ => PerMinute(Limits(ctx).SignUpPerMinute)));
                    o.AddPolicy(TOP4HoneyChains.Web.Controllers.ConsumerController.RateSignIn,
                        ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("all", _ => PerMinute(Limits(ctx).SignInPerMinute)));
                    // feedback: per account (the endpoint requires a signed-in consumer) ...
                    o.AddPolicy(TOP4HoneyChains.Web.Controllers.ConsumerController.RateFeedback,
                        ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous", _ => PerMinute(Limits(ctx).FeedbackPerAccountPerMinute)));
                    // ... and a global ceiling for all accounts together
                    o.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.CreateChained(
                        System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                        ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName == TOP4HoneyChains.Web.Controllers.ConsumerController.RateFeedback
                            ? System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("feedback-all", _ => PerMinute(Limits(ctx).FeedbackPerMinute))
                            : System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("none")),
                        // the assistant: the daily window per account (the 5-minute window is its endpoint policy below)
                        System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                        ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName == TOP4HoneyChains.Web.Controllers.AssistantController.RatePolicy
                            ? System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("assistant-day:" + AccountOf(ctx), _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                                { PermitLimit = Math.Max(1, AssistantLimits(ctx).MessagesPerDay), Window = TimeSpan.FromDays(1), QueueLimit = 0 })
                            : System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("none")));
                    // D-113: the assistant per account, 5-minute window (Assistant:MessagesPer5Minutes)
                    o.AddPolicy(TOP4HoneyChains.Web.Controllers.AssistantController.RatePolicy,
                        ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("assistant:" + AccountOf(ctx), _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            { PermitLimit = Math.Max(1, AssistantLimits(ctx).MessagesPer5Minutes), Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
                    // over the assistant's limits: a short friendly message as JSON, never an error page
                    o.OnRejected = async (context, ct) =>
                    {
                        var http = context.HttpContext;
                        if (http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName != TOP4HoneyChains.Web.Controllers.AssistantController.RatePolicy)
                            return;
                        var l = http.RequestServices.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<SharedResource>>();
                        await http.Response.WriteAsJsonAsync(new
                        {
                            outcome = TOP4HoneyChains.Web.Services.Assistant.TurnOutcomes.RateLimited, blocks = Array.Empty<object>(),
                            notice = l["Assistant.Busy"].Value, fallback = new { href = "/MyWork/Index", label = l["Work.Title"].Value }
                        }, ct);
                    };
                });
            }
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy(AuthPolicies.PanelUser, p => p.RequireAuthenticatedUser().AddRequirements(new PanelUserRequirement()));
                options.AddPolicy(AuthPolicies.PlatformAdmin, p => p.RequireRole(CurrentOrg.AdminRole));
                options.AddPolicy(AuthPolicies.SignedIn, p => p.RequireAuthenticatedUser());
                // D-78 P3: the beekeeper portal
                options.AddPolicy(AuthPolicies.BeekeeperSelf, p => p.RequireAuthenticatedUser().AddRequirements(new TOP4HoneyChains.Web.Filters.BeekeeperSelfRequirement()));
                // D-47: safety net - an endpoint without an explicit policy or [AllowAnonymous] requires sign-in
                options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            });

            builder.Services.AddControllersWithViews(options =>
            {
                // Every unsafe request (POST/PUT/DELETE) must carry the anti-forgery token
                options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());

                // FK/unique violations on save/delete -> friendly message instead of HTTP 500
                options.Filters.Add<DbUpdateExceptionFilter>();

                // D-78: notices to accept (and, from P1 credentials, the forced first password change) before the panel opens
                options.Filters.AddService<AccountGateFilter>();

                // Server messages are written in English and translated at display time (English stays the fallback)
                options.Filters.Add<TranslateModelStateFilter>();

                // An empty number/date field posts "" and used to show "The value '' is invalid."
                options.ModelBindingMessageProvider.SetValueMustNotBeNullAccessor(_ => "This field is required.");

                // Decimal input must not depend on the UI language: "1.5" and "1,5" both mean 1.5 (ENG-07)
                options.ModelBinderProviders.Insert(0, new TOP4HoneyChains.Web.ModelBinding.FlexibleDecimalModelBinderProvider());
            })
            // Validation attribute messages are looked up in SharedResource by their English text
            .AddDataAnnotationsLocalization(o => o.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(TOP4HoneyChains.Web.SharedResource)));

            // D-67: errors also go to App_Data/logs, with the reference the error page shows
            builder.Logging.AddProvider(new ErrorFileLoggerProvider(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "logs")));

            return localizationOptions;
        }

        // D-113 (docs/design/assistant.md): the chat assistant. Features:Assistant (default false) switches it on; with a real provider
        // the startup guard also needs the database in Assistant:AllowedDatabases. Off leaves no trace: the endpoints answer 404, no
        // menu entry, no provider call, and nothing reads the assistant's tables (the application starts without them).
        private static void AddAssistant(WebApplicationBuilder builder)
        {
            builder.Services.Configure<TOP4HoneyChains.Web.Services.Assistant.AssistantOptions>(builder.Configuration.GetSection("Assistant"));
            // decided once from the final configuration (resolved at the start of the pipeline, so a wrong setting stops the start)
            builder.Services.AddSingleton(sp =>
            {
                var config = sp.GetRequiredService<IConfiguration>();
                var options = config.GetSection("Assistant").Get<TOP4HoneyChains.Web.Services.Assistant.AssistantOptions>() ?? new();
                var switchedOn = config.GetSection("Features").Get<FeatureFlags>()?.Assistant == true;
                if (!switchedOn)
                    return new TOP4HoneyChains.Web.Services.Assistant.AssistantStartup(false, null);
                var errors = options.StartErrors().ToList();
                if (errors.Count > 0)
                    throw new InvalidOperationException("Assistant configuration: " + string.Join(" ", errors));
                return new TOP4HoneyChains.Web.Services.Assistant.AssistantStartup(true,
                    options.GuardRefusal(TOP4HoneyChains.Web.Services.Assistant.AssistantOptions.DatabaseOf(config.GetConnectionString("DefaultConnection"))));
            });
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Assistant.AssistantTables>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.AssistantGate>();
            // own context, no AuditInterceptor: conversations never reach the audit chain (brief rule 8)
            builder.Services.AddDbContext<TOP4HoneyChains.Web.Services.Assistant.AssistantDbContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Assistant.Model.FakeScript>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.Model.FakeAssistantModel>();
            builder.Services.AddHttpClient<TOP4HoneyChains.Web.Services.Assistant.Model.OpenAICompatibleModel>((sp, c) =>
                c.Timeout = TimeSpan.FromSeconds(Math.Max(5, sp.GetRequiredService<IOptions<TOP4HoneyChains.Web.Services.Assistant.AssistantOptions>>().Value.TimeoutSeconds)));
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.Model.AssistantModelFactory>();
            foreach (var tool in new[]
                     {
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.MyWorkTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.MyAreasTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.FindBeekeeperTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.LotStatusTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.BatchStatusTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.LabResultsTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.ListRecordsTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.FeedbackListTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.ExplainTermTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.ProposeBatchTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.ProposeFeedbackReplyTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.OpenPageTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.NotInRecordsTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.MyPagesTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.PlatformOverviewTool),
                         typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.HowToTool), typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.OrgFactsTool)
                     })
                builder.Services.AddSingleton(typeof(TOP4HoneyChains.Web.Services.Assistant.Tools.IAssistantTool), tool);
            builder.Services.AddSingleton<TOP4HoneyChains.Web.Services.Assistant.Tools.AssistantToolRegistry>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.Privacy.ScopeDirectoryBuilder>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.RouteLinker>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.ReplyRenderer>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.AssistantService>();
            builder.Services.AddScoped<TOP4HoneyChains.Web.Services.Assistant.AssistantActions>();
            builder.Services.AddHostedService<TOP4HoneyChains.Web.Services.Assistant.AssistantRetention>();
        }

        public static void UsePipeline(WebApplication app, RequestLocalizationOptions localizationOptions)
        {
            // the startup guard's refusal (never a key or a value)
            if (app.Services.GetRequiredService<TOP4HoneyChains.Web.Services.Assistant.AssistantStartup>() is { SwitchedOn: true, Refusal: { } refused })
                app.Logger.LogWarning("Features:Assistant is on but the assistant stays off: {Reason}", refused);

            // D-88: the phone page's link, printed once the addresses are known (fake provider outside Production only)
            if (TOP4HoneyChains.Web.Services.Messaging.PhonePage.Available(app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TOP4HoneyChains.Web.Services.Messaging.SmsOptions>>().Value, app.Environment))
            {
                var phoneKey = app.Services.GetRequiredService<TOP4HoneyChains.Web.Services.Messaging.PhonePageKey>();
                app.Lifetime.ApplicationStarted.Register(() =>
                {
                    foreach (var url in app.Urls)
                        Console.WriteLine("Test SMS phone page: " + TOP4HoneyChains.Web.Services.Messaging.PhonePage.Link(url, phoneKey.Value, "<number, digits only, e.g. 905550000101>"));
                    if (phoneKey.Generated)
                        Console.WriteLine("  (a new key at every start; run-demo.ps1 keeps one in dotnet user-secrets as Sms:PhonePageKey)");
                });
            }

            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Dashboard/Error");
            }
            // D-86: a demo site is never indexed, and answers nothing until its guard has found the demo marker in the database
            {
                var demo = app.Services.GetRequiredService<DemoMode>();
                if (demo.Enabled)
                    app.Use(async (context, next) =>
                    {
                        if (!demo.DatabaseOk)
                        {
                            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                            return;
                        }
                        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                        if (context.Request.Path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            context.Response.ContentType = "text/plain";
                            await context.Response.WriteAsync("User-agent: *\nDisallow: /\n");
                            return;
                        }
                        await next();
                    });
            }
            // D-67: branded pages for 404 and other status codes without a body; unhandled exceptions are logged with a reference
            app.UseStatusCodePagesWithReExecute("/Dashboard/Status", "?code={0}");
            app.UseMiddleware<UnhandledExceptionLoggingMiddleware>();
            // D-13: TLS ends at IIS (certificate and binding by the university IT); the app redirects HTTP to HTTPS
            // and sends HSTS in Production only. Under IIS the HTTPS port comes from the binding (ANCM_HTTPS_PORT).
            if (app.Environment.IsProduction())
            {
                app.UseHsts();
                app.UseHttpsRedirection();
            }

            app.UseResponseCompression();

            // D-70: AVIF landing images are not in the default content-type map; without it they fall through to the sign-in redirect
            {
                var staticTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
                staticTypes.Mappings[".avif"] = "image/avif";
                app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticTypes });
            }

            app.UseRouting();
            {
                var refText = app.Services.GetRequiredService<RefText>();
                Origin.Translate = (code, name) => refText.Country(code, name);
            }
            app.UseRequestLocalization(localizationOptions);
            app.UseAuthentication();
            app.UseRateLimiter();   // D-87: after authentication, so the feedback limit can be kept per account
            // D-78 P3: a beekeeper account reaches only its portal and the public pages (403 elsewhere)
            app.UseMiddleware<TOP4HoneyChains.Web.Filters.BeekeeperBoundaryMiddleware>();
            app.UseAuthorization();


            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");



        }
    }
}
