using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Engine;

namespace LPCS.LicenseService.DTOs
{
    /// <summary>Output of the solver for one user.</summary>
    public sealed class OptimizationResult
    {
        public required decimal TotalPrice { get; init; }
        public required List<LicenseComponentMap> SelectedSkus { get; init; }
        public required BitSet Covered { get; init; }
        public required BitSet Needed { get; init; }
    }
}
