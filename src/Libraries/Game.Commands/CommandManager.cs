using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using CommandLine;
using CommandLine.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Game;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Commands;

internal class CommandManager : ICommandManager, ILoadable
{
    private readonly ILogger<CommandManager> _logger;
    private readonly ICacheManager _cacheManager;
    private readonly SortedDictionary<string, CommandDescriptor> _commandHandlers = new();
    public Dictionary<Guid, PermissionGroup> Groups { get; } = new();

    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<GameCommandOptions> _options;
    private readonly IGmCommandLog? _gmLog;
    private readonly TimeProvider _time;

    private static readonly Parser ParserInstance = new Parser(settings =>
        {
            settings.CaseInsensitiveEnumValues = true;
            settings.HelpWriter = null;
        }
    );

    public CommandManager(ILogger<CommandManager> logger, ICacheManager cacheManager,
        IServiceProvider serviceProvider, IOptions<GameCommandOptions> options, IGmCommandLog? gmLog = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _cacheManager = cacheManager;
        _serviceProvider = serviceProvider;
        _options = options;
        _gmLog = gmLog;
    }

    public void Register(string ns, Assembly? assembly = null)
    {
        _logger.LogDebug("Registring commands from namespace {Namespace}", ns);
        if (assembly is null) assembly = Assembly.GetAssembly(typeof(CommandManager))!;

        var types = assembly.GetTypes().Where(t => string.Equals(t.Namespace, ns, StringComparison.Ordinal))
            .Where(t => (t.GetInterfaces().Any(x =>
                             x.IsGenericType && x.GetGenericTypeDefinition() == typeof(ICommandHandler<>))
                         || typeof(ICommandHandler).IsAssignableFrom(t)) && t.IsClass && !t.IsAbstract)
            .ToArray();

        foreach (var type in types)
        {
            var cmdAttrs = type.GetCustomAttributes<CommandAttribute>().ToList();
            if (cmdAttrs.Count > 0)
            {
                foreach (var cmdAttr in cmdAttrs)
                {
                    ProcessCommandAttribute(type, cmdAttr);
                }
            }
            else
            {
                _logger.LogWarning("Command {Type} does not have a CommandAttribute", type.Name);
            }
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug(
                "Found {Count:d} in assembly {Assembly} command handlers:\n{CommandHandlerTypes}", types.Length,
                assembly.FullName,
                types.Select(x => x.FullName));
        }

        void ProcessCommandAttribute(Type type, CommandAttribute? cmdAttr)
        {
            if (cmdAttr is null)
            {
                _logger.LogWarning(
                    "Command handler {Type} is implementing {HandlerInterface} but is missing a {AttributeName}",
                    type.Name, nameof(ICommandHandler), nameof(CommandAttribute));
                return;
            }

            var cmd = cmdAttr.Name;
            var desc = cmdAttr.Description;
            var bypass = type.GetCustomAttribute<CommandNoPermissionAttribute>() is not null;
            Type? optionsType = null;
            var intf = type.GetInterfaces().FirstOrDefault(x =>
                x.IsGenericType && x.GetGenericTypeDefinition() == typeof(ICommandHandler<>));
            if (intf is not null)
            {
                optionsType = intf.GenericTypeArguments[0];
            }

            _commandHandlers.Add(cmd, new CommandDescriptor(type, cmd, desc, optionsType, bypass));
        }
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        _logger.LogInformation("Initialize permissions");
        var permissionKeys = await _cacheManager.KeysAsync("perm:*");

        foreach (var p in permissionKeys)
        {
            await _cacheManager.DelAsync(p);
        }

        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICommandPermissionRepository>();
            var groups = await repository.GetGroupsAsync();
            Groups.Clear();
            foreach (var group in groups)
            {
                Groups.Add(group.Id, group);
            }
        }
    }

    public async Task ReloadAsync(CancellationToken token = default)
    {
        Groups.Clear();
        await LoadAsync(token);
    }

    public bool HavePerm(Guid group, string cmd)
    {
        if (!Groups.TryGetValue(group, out var g))
        {
            return false;
        }

        foreach (var p in g.Permissions)
        {
            if (p == cmd)
            {
                return true;
            }
        }

        return false;
    }

    public bool CanUseCommand(IPlayerEntity player, string cmd)
    {
        if (_commandHandlers[cmd].BypassPerm)
        {
            return true;
        }

        foreach (var group in player.Groups)
        {
            if (group == PermGroup.OperatorGroup)
            {
                return true;
            }
            else if (HavePerm(group, cmd))
            {
                return true;
            }
        }

        return false;
    }

    public async Task HandleAsync(IGameConnection connection, string chatline)
    {
        if (connection.Player is null)
        {
            _logger.LogCritical("Cannot handle command if connection's player is null. This should never happen");
            return;
        }

        var args = SplitArgs(chatline.TrimStart('/'));
        var command = args[0];
        var argsWithoutCommand = args.Skip(1).ToArray();

        if (command.Equals("help", StringComparison.InvariantCultureIgnoreCase))
        {
            // special case for help

            // only what this player may use: a player never learns the GM commands from it (S1-41)
            connection.Player.SendChatMessage("The following commands are available:");
            foreach (var handler in _commandHandlers)
            {
                if (CanUseCommand(connection.Player, handler.Key))
                    connection.Player.SendChatInfo($"- /{handler.Key}");
            }
        }
        else
        {
            if (_commandHandlers.TryGetValue(command, out var commandCache))
            {
                // what a GM command gives or takes is a GmCommand movement; the commands every player may use say so apart
                using var move = QuantumCore.API.Core.Models.MoveScope.Begin(commandCache.BypassPerm
                    ? QuantumCore.API.Core.Models.MoveReason.PlayerCommand
                    : QuantumCore.API.Core.Models.MoveReason.GmCommand);
                if (!CanUseCommand(connection.Player, command))
                {
                    Finish(Begin(connection, commandCache, argsWithoutCommand, null), GmCommandResult.REFUSED, "permission");
                    connection.Player.SendChatInfo("You don't have enough permission to use this command");
                    return;
                }

                if (commandCache.OptionsType is not null)
                {
                    var parserMethod = typeof(Parser)
                        .GetMethods()
                        .Single(x => x.Name == nameof(Parser.ParseArguments) && x.GetParameters().Length == 1)
                        .MakeGenericMethod(commandCache.OptionsType);

                    // basically makes a ICommandHandler<TCommandOptions> for the given command
                    // creates a context with the given CommandContext<TCommandContext>
                    // invokes the command
                    // this may be improved in the future (caching)

                    var parserResult = parserMethod.Invoke(ParserInstance, [argsWithoutCommand])!;

                    if (parserResult.GetType().IsGenericType &&
                        parserResult.GetType().GetGenericTypeDefinition() == typeof(NotParsed<>))
                    {
                        var resultType = typeof(ParserResult<>).MakeGenericType(commandCache.OptionsType);
                        var errors =
                            (IEnumerable<Error>)resultType.GetProperty(nameof(ParserResult<>.Errors))!.GetValue(
                                parserResult)!;

                        Finish(Begin(connection, commandCache, argsWithoutCommand, null), GmCommandResult.REFUSED, "arguments");
                        if (_options.Value.StrictMode)
                        {
                            throw new CommandValidationException(command)
                            {
                                Errors = [.. errors.Select(e => e.GetType().Name)]
                            };
                        }
                        else
                        {
                            Func<HelpText, HelpText> helpTextFunc = h =>
                            {
                                h.Copyright = "";
                                h.AutoVersion = false;
                                h.AutoHelp = false;
                                h.Heading = "";
                                return h;
                            };
                            Func<Example, Example> exampleFunc = example => example;
                            var verbsIndex = false;
                            var maxDisplayWidth = 80;
                            var helpTextMethod = typeof(HelpText)
                                .GetMethods(BindingFlags.Static | BindingFlags.Public)
                                .First(x => x.Name == nameof(HelpText.AutoBuild) && x.GetParameters().Length == 5)
                                .MakeGenericMethod(commandCache.OptionsType);
                            var help = (HelpText)helpTextMethod.Invoke(null,
                                [parserResult, helpTextFunc, exampleFunc, verbsIndex, maxDisplayWidth])!;
                            var messages = help.ToString().Split(Environment.NewLine)
                                .Where(x => !string.IsNullOrWhiteSpace(x));
                            connection.Player.SendChatInfo("Command validation failed:");
                            foreach (var message in messages)
                            {
                                connection.Player.SendChatInfo(message);
                            }

                            return;
                        }
                    }

                    var methodInfo = typeof(ParserResultExtensions).GetMethods().Single(x =>
                    {
                        var nameMatches = x.Name == nameof(ParserResultExtensions.MapResult);
                        if (!nameMatches) return false; // return early
                        var parameters = x.GetParameters();
                        if (parameters.Length != 3) return false; // return early
                        var param1 = parameters[0].ParameterType;
                        var param2 = parameters[1].ParameterType;
                        var param3 = parameters[2].ParameterType;
                        return param1.IsGenericType &&
                               param1.GetGenericTypeDefinition() == typeof(ParserResult<>) &&
                               param1.GenericTypeArguments[0].IsGenericParameter &&
                               param2.IsGenericType &&
                               param2.GetGenericTypeDefinition() == typeof(Func<,>) &&
                               param3.IsGenericType &&
                               param3.GetGenericTypeDefinition() == typeof(Func<,>) &&
                               param3.GenericTypeArguments[0] == typeof(IEnumerable<Error>);
                    });
                    var genericMethod =
                        methodInfo.MakeGenericMethod(commandCache.OptionsType, commandCache.OptionsType);
                    var successParam = Expression.Parameter(commandCache.OptionsType, "x");
                    var successExpression = Expression.Lambda(successParam, successParam);
                    var errorParam = Expression.Parameter(typeof(IEnumerable<Error>), "x");
                    var errorConstant = Expression.Constant(Activator.CreateInstance(commandCache.OptionsType));
                    var errorExpression = Expression.Lambda(errorConstant, errorParam);
                    var options =
                        genericMethod.Invoke(null,
                            [parserResult, successExpression.Compile(), errorExpression.Compile()])!;

                    // The line is built before anything runs (a command may close the connection or remove the player),
                    // and written when it ends, whatever way it ends
                    var entry = Begin(connection, commandCache, argsWithoutCommand, options);
                    var result = GmCommandResult.FAILED;
                    string? detail = "unfinished";
                    try
                    {
                        var ctx = Activator.CreateInstance(
                            typeof(CommandContext<>).MakeGenericType(commandCache.OptionsType),
                            new[] { connection.Player, options })!;
                        var cmdExecuteMethodInfo = typeof(ICommandHandler<>).MakeGenericType(commandCache.OptionsType)
                            .GetMethod(nameof(ICommandHandler<>.ExecuteAsync))!;
                        await using var scope = _serviceProvider.CreateAsyncScope();
                        var cmd = ActivatorUtilities.CreateInstance(scope.ServiceProvider, commandCache.Type);

                        try
                        {
                            await (Task)cmdExecuteMethodInfo.Invoke(cmd, [ctx])!;
                            result = GmCommandResult.EXECUTED;
                            detail = null;
                        }
                        catch (Exception e)
                        {
                            detail = (e as TargetInvocationException)?.InnerException?.GetType().Name ?? e.GetType().Name;
                            _logger.LogError(e, "Failed to execute command {Type}!", commandCache.Type.Name);
                            connection.Player?.SendChatInfo($"Failed to execute command {command}");
                        }
                    }
                    catch (Exception e)
                    {
                        detail = e.GetType().Name;
                        throw;
                    }
                    finally
                    {
                        Finish(entry, result, detail);
                    }
                }
                else
                {
                    var entry = Begin(connection, commandCache, argsWithoutCommand, null);
                    var result = GmCommandResult.FAILED;
                    string? detail = "unfinished";
                    try
                    {
                        await using var scope = _serviceProvider.CreateAsyncScope();
                        var cmd = (ICommandHandler)ActivatorUtilities.CreateInstance(scope.ServiceProvider,
                            commandCache.Type);
                        await cmd.ExecuteAsync(new CommandContext(connection.Player));
                        result = GmCommandResult.EXECUTED;
                        detail = null;
                    }
                    catch (Exception e)
                    {
                        detail = e.GetType().Name;
                        throw;
                    }
                    finally
                    {
                        Finish(entry, result, detail);
                    }
                }
            }
            else if (_options.Value.StrictMode)
            {
                throw new CommandHandlerNotFoundException(command);
            }
            else
            {
                connection.Player.SendChatInfo($"Unknown command {command}");
            }
        }
    }

    /// <summary>
    /// S2-49: the line of a command that needs a permission (the ones every player may use are left out), with who, what
    /// and the target, built before the command runs. Null when nothing is to be recorded.
    /// </summary>
    private GmCommandRecord? Begin(IGameConnection connection, CommandDescriptor descriptor, string[] args,
        object? options)
    {
        if (_gmLog is null || descriptor.BypassPerm || connection.Player is not { } player) return null;
        try
        {
            string? target = null;
            if (options is not null &&
                options.GetType().GetProperty("Target") is { PropertyType: var type } property && type == typeof(string))
            {
                target = (string?)property.GetValue(options);
            }

            return new GmCommandRecord(_time.GetUtcNow().UtcDateTime, connection.AccountId ?? Guid.Empty,
                player.Player.Id, player.Name, descriptor.Command, MaskArguments(args, descriptor.OptionsType), target,
                GmCommandResult.NONE, null);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "A GM command could not be recorded");
            return null;
        }
    }

    /// <summary>Hands the line to the queue of the log with its result; only a channel write, and a failure never stops the command</summary>
    private void Finish(GmCommandRecord? entry, GmCommandResult result, string? detail)
    {
        if (entry is null || _gmLog is null) return;
        try
        {
            _gmLog.Record(entry with { Outcome = result, Detail = detail });
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "A GM command could not be recorded");
        }
    }

    private static readonly string[] SecretOptions = ["pass", "pwd", "token", "secret", "key", "code"];

    /// <summary>
    /// The arguments as one line; the value of an option whose name looks like a secret is replaced by ***, and so is
    /// a positional argument whose option (<c>[Value(n)]</c>) has such a name (a <c>Password</c> property, say)
    /// </summary>
    internal static string MaskArguments(string[] args, Type? optionsType = null)
    {
        var secretPositions = optionsType?.GetProperties()
            .Select(p => (Position: p.GetCustomAttribute<CommandLine.ValueAttribute>()?.Index, p.Name))
            .Where(x => x.Position is not null && IsSecretName(x.Name)).Select(x => x.Position!.Value).ToHashSet() ?? [];
        var builder = new StringBuilder();
        var maskNext = false;
        var position = 0;
        foreach (var arg in args)
        {
            if (builder.Length > 0) builder.Append(' ');
            var shown = arg;
            if (maskNext)
            {
                shown = "***";
                maskNext = false;
            }
            else if (arg.StartsWith('-'))
            {
                var equals = arg.IndexOf('=', StringComparison.Ordinal);
                var name = equals < 0 ? arg : arg[..equals];
                if (IsSecretName(name))
                {
                    if (equals >= 0) shown = name + "=***";
                    else maskNext = true;
                }
            }
            else if (secretPositions.Contains(position++))
            {
                shown = "***";
            }

            builder.Append(shown.Contains(' ', StringComparison.Ordinal) ? $"\"{shown}\"" : shown);
        }

        return builder.ToString();
    }

    private static bool IsSecretName(string name) =>
        SecretOptions.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static string[] SplitArgs(ReadOnlySpan<char> input)
    {
        var args = new List<string>();
        StringBuilder? builder = null;
        var tokenStart = 0;
        var segmentStart = 0;
        var inQuotes = false;
        var tokenStarted = false;

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];

            if (c == '\\' && i + 1 < input.Length &&
                (input[i + 1] == '"' || input[i + 1] == '\\'))
            {
                builder ??= new StringBuilder();
                builder.Append(input[segmentStart..i]);
                builder.Append(input[i + 1]);

                i++;
                segmentStart = i + 1;
                tokenStarted = true;
            }
            else if (c == '"')
            {
                builder ??= new StringBuilder();
                builder.Append(input[segmentStart..i]);

                inQuotes = !inQuotes;
                segmentStart = i + 1;
                tokenStarted = true; // Preserves empty quoted args: ""
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (tokenStarted)
                {
                    if (builder is null)
                        args.Add(input[tokenStart..i].ToString());
                    else
                    {
                        builder.Append(input[segmentStart..i]);
                        args.Add(builder.ToString());
                        builder = null;
                    }

                    tokenStarted = false;
                }

                tokenStart = i + 1;
                segmentStart = i + 1;
            }
            else
            {
                tokenStarted = true;
            }
        }

        if (inQuotes)
            throw new FormatException("Unclosed double quote.");

        if (tokenStarted)
        {
            if (builder is null)
                args.Add(input[tokenStart..].ToString());
            else
            {
                builder.Append(input[segmentStart..]);
                args.Add(builder.ToString());
            }
        }

        return [.. args];
    }
}