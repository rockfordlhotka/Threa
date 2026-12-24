using Csla.Configuration;
using GameMechanics;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Server.Circuits;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Radzen;
using Threa.Components;
using Threa.Dal;
using Threa.Services;
using Threa.Client.Services;
using ModelContextProtocol.Extensions.Tasks;
using Threa.Mcp;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

// Every interactive page runs on the server (InteractiveServer); Threa.Client is a Razor class library
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
  .AddCookie()
  // AI agents running a table's NPCs authenticate to /mcp with the table's agent key
  .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, AgentKeyAuthenticationHandler>(
      AgentKeyAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization(options =>
    options.AddPolicy(AgentKeyAuthenticationHandler.PolicyName, policy => policy
        .AddAuthenticationSchemes(AgentKeyAuthenticationHandler.SchemeName)
        .RequireClaim(AgentKeyAuthenticationHandler.TableIdClaim)));
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddTransient<RenderModeProvider>();
builder.Services.AddScoped<ActiveCircuitState>();
builder.Services.AddScoped<CircuitIdProvider>();
builder.Services.AddSingleton<PlayerConnectionTracker>();
builder.Services.AddScoped(typeof(CircuitHandler), typeof(ActiveCircuitHandler));

builder.Services.AddCsla(o => o
    .AddAspNetCore()
    .AddServerSideBlazor(o => o.UseInMemoryApplicationContextManager = true));

builder.Services.AddSqlite();
builder.Services.AddGameMechanics();
builder.Services.AddInMemoryMessaging();

// Radzen services
builder.Services.AddScoped<DialogService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<TooltipService>();
builder.Services.AddScoped<ContextMenuService>();

// NPC auto-naming service (session-scoped)
builder.Services.AddScoped<NpcAutoNamingService>();

// MCP endpoint for AI agents running a table's NPCs (design/NPC_AGENT_MCP.md).
// Stateless streamable HTTP: it runs in this process because combat (targeting, messaging)
// lives in in-memory singletons here.
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "threa", Version = Threa.BuildInfo.Version };
        options.ServerInstructions =
            "Threa is a tabletop RPG assistant. Your agent key belongs to one game table, and you run " +
            "that table's NPCs for its game master. Start with get_table_state, then get_npc for the " +
            "NPCs you control, and get_table_log for what the table's log says so far (the GM-only lines " +
            "flagged: an NPC mustn't act on or say what only the GM knows). Then loop: wait_for_npc_turn " +
            "(pass back its cursor) tells you when an NPC has something to decide - or when the GM " +
            "announces something (Announcement) or a player character walks into an NPC's sight out of " +
            "combat (Sighted); read what you need, decide, propose, and wait again. Everything an " +
            "NPC does is a proposal the GM approves or rejects: attack, defend (attacks on NPCs are in " +
            "get_pending_attacks; the NPC's stance picks the defense when you name none), set_stance " +
            "(parry mode, dodge focus, block with shield), set_disposition (propose the NPC's side " +
            "changing - hostile, neutral or friendly - for the GM to approve), say (the NPC speaks a line " +
            "in character; not an action), use_skill (skill and " +
            "attribute checks), take_action (a named action - \"Bar the door\" - as a player's Anonymous " +
            "Action: one action, a full round or N rounds, with or without an attribute check), treat " +
            "(medical treatment), rest, " +
            "reload and unload (get_ammo lists what fits), equip and unequip (get_inventory lists what " +
            "it carries), toggle_effect and use_item, and during " +
            "the round timeline's calls buy_back_time and " +
            "act_in_next_phase. Those tools and wait_for_npc_turn wait, so call them as tasks if you " +
            "can. On the battle map (get_surroundings says what the NPC sees there, from its own eyes, and " +
            "its Hazards: the traps on the map it knows of) " +
            "move, turn, set_posture (stand, crouch, go prone) and set_door (open or close a door) aren't proposals: " +
            "they're done at once and the GM sees them. move steps round the traps that would fire on the NPC " +
            "(throughTraps walks through them anyway); one that fires only on PCs is safe for them. " +
            "An NPC in an extended action may take_step, leave_extended_action or - as its leader - " +
            "complete_extended_action. " +
            "When the GM calls for a roll from NPCs (a RollCall need), answer_roll_call answers each NPC at once (not a proposal; " +
            "not an action; a boost is your choice). A power cast on an NPC (a PowerOffer need) waits for answer_power_offer: " +
            "accept it, or resist it (then defend the resisted attack it starts); there is no free decline. " +
            "get_proposals lists what is still waiting for the GM. To create NPCs the GM asked for, read " +
            "get_npc_catalog, then propose the whole batch with create_npcs (the GM approves it; the NPCs " +
            "spawn hidden, agent-run unless the GM says they'll run one). Full guide: the threa skill " +
            "document (Threa/Threa/Mcp/SKILL.md in the Threa repo).";
    })
    .WithHttpTransport(o => o.Stateless = true)
    // The action tools wait for the GM, and wait_for_npc_turn for the table, so they run as tasks when the client opts in. One
    // process with an in-memory store: a restart loses in-flight tasks (and the GM's queue).
    .WithTasks(new InMemoryMcpTaskStore { DefaultTimeToLive = TimeSpan.FromHours(2) },
        t => t.ExecutionModeSelector = NpcAgentCallMode.Select)
    .WithRequestFilters(f =>
    {
        // The waiting tools (wait_for_npc_turn and the GM-decision tools) keep their call alive with
        // progress notifications while they wait (NpcAgentProgress); a task's tool runs detached from
        // the request's execution context (NpcAgentCallMode), so that filter goes innermost
        f.AddCallToolFilter(NpcAgentProgress.KeepWaitingCallsAlive);
        f.AddCallToolFilter(NpcAgentStatusTools.NotePresence);
        f.AddCallToolFilter(NpcAgentCallMode.DetachTasks);
    })
    // The tools' results are serialized with nulls written (NpcAgentToolJson): the generated output
    // schemas require every constructor parameter, so omitting null properties failed validation
    .WithTools<NpcAgentTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentActionTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentTurnTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentRollCallTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentPowerOfferTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentCreationTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentPlanTools>(NpcAgentToolJson.SerializerOptions)
    .WithTools<NpcAgentStatusTools>(NpcAgentToolJson.SerializerOptions);

// Health checks for Kubernetes probes
builder.Services.AddHealthChecks();

// OpenTelemetry — exports traces, metrics, and logs to Grafana Alloy via OTLP
var otelConfig = builder.Configuration.GetSection("OpenTelemetry");
var serviceName = otelConfig["ServiceName"] ?? "threa";
var otlpEndpoint = otelConfig["OtlpEndpoint"] ?? "http://localhost:4317";

builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(serviceName))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint)))
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint)));

builder.Logging.AddOpenTelemetry(o =>
{
    o.IncludeScopes = true;
    o.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(otlpEndpoint));
});

var app = builder.Build();

// Reset all connection statuses on startup since no circuits exist yet
using (var scope = app.Services.CreateScope())
{
    var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
    try
    {
        var reset = await tableDal.ResetAllConnectionStatusesAsync();
        app.Logger.LogInformation("Reset {Count} character connection statuses to Disconnected", reset);
    }
    catch (Exception ex)
    {
        // Stale "connected" badges are cosmetic; don't keep the site from starting
        app.Logger.LogError(ex, "Couldn't reset character connection statuses");
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.MapStaticAssets();
app.UseAntiforgery();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapMcp("/mcp").RequireAuthorization(AgentKeyAuthenticationHandler.PolicyName);
// Battle map images from the database, for whoever may see them (the service checks)
app.MapMapImages();

// Dev-only: disposable test tables for pointing a real agent at /mcp locally
// (design/NPC_AGENT_MCP.md "Trying a real agent locally"). They don't exist outside Development.
if (app.Environment.IsDevelopment())
    app.MapDevTestTables();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Threa.Client.Components._Imports).Assembly);

app.Run();

public partial class Program;
