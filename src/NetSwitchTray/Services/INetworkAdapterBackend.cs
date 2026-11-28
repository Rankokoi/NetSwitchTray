using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetSwitchTray.Models;

namespace NetSwitchTray.Services
{
    public sealed class AdapterCommandResult
    {
        public bool Succeeded { get; private set; }
        public string ErrorMessage { get; private set; }

        public AdapterCommandResult(bool succeeded, string errorMessage = null)
        {
            Succeeded = succeeded;
            ErrorMessage = errorMessage;
        }

        public static AdapterCommandResult Ok
        {
            get { return new AdapterCommandResult(true, null); }
        }

        public static AdapterCommandResult Fail(string error)
        {
            return new AdapterCommandResult(false, error);
        }
    }

    public interface INetworkAdapterBackend
    {
        Task<AdapterState> GetAdapterStateAsync(string adapterName, CancellationToken cancellationToken = default(CancellationToken));
        Task<NetworkSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default(CancellationToken));
        Task<AdapterCommandResult> EnableAdapterAsync(string adapterName);
        Task<AdapterCommandResult> DisableAdapterAsync(string adapterName);
        Task<AdapterCommandResult> SetInterfaceMetricAsync(uint interfaceIndex, int metric);
        Task<IList<string>> ListAllAdapterNamesAsync(CancellationToken cancellationToken = default(CancellationToken));
    }
}
