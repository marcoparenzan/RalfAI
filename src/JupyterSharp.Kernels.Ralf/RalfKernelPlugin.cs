using JupyterSharp.Kernels.Abstractions;

namespace JupyterSharp.Kernels.Ralf;

/// <summary>The entire surface a JupyterSharp host needs to load this plugin, see <see cref="IKernelPlugin"/>.</summary>
public sealed class RalfKernelPlugin : IKernelPlugin
{
    public string KernelId => "ralf";

    public IKernel CreateKernel(INotebookHost notebookHost) => new RalfKernel(notebookHost);
}
