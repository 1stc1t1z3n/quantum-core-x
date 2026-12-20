using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;

namespace QuantumCore.Tests;

/// <summary>
/// Linked into every test project that starts Testcontainers. Test containers must not open a Windows Firewall
/// prompt: nothing may listen outside 127.0.0.1.
/// </summary>
internal static class LoopbackContainers
{
    /// <summary>
    /// Publishes the ports only on 127.0.0.1, starts no Ryuk container (it listens on every interface) and lets
    /// Docker remove the container when it is stopped. Without Ryuk, whoever starts the container must dispose it.
    /// </summary>
    public static TBuilder OnLoopbackOnly<TBuilder, TContainer, TConfiguration>(
        this ContainerBuilder<TBuilder, TContainer, TConfiguration> builder)
        where TBuilder : ContainerBuilder<TBuilder, TContainer, TConfiguration>
        where TContainer : IContainer
        where TConfiguration : IContainerConfiguration
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .WithCleanUp(false)
            .WithAutoRemove(true)
            .WithCreateParameterModifier(parameters =>
            {
                foreach (var binding in parameters.HostConfig!.PortBindings!.Values.SelectMany(x => x))
                {
                    binding.HostIP = "127.0.0.1";
                }
            });
    }
}
