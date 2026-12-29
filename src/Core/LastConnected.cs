using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace M365Offboarder.Core
{
    /// When this app last signed in to a client, for the client list.
    public static class LastConnected
    {
        /// A client that was connected before the app kept the date still has its verified tenant.
        public static bool Known(ClientProfile p) { return p.LastConnectedUtc.HasValue || !string.IsNullOrEmpty(p.TenantId); }

        public static string Text(ClientProfile p, DateTime nowLocal)
        {
            if (!p.LastConnectedUtc.HasValue) return Known(p) ? "Connected before" : "Not connected yet";
            DateTime day = p.LastConnectedUtc.Value.ToLocalTime().Date, today = nowLocal.Date;
            if (day == today) return "Connected today";
            if (day == today.AddDays(-1)) return "Connected yesterday";
            return "Connected " + day.ToString(day.Year == today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture);      // English like the rest of the app
        }

        /// Last connected first, then the ones never connected by name.
        public static List<ClientProfile> Sort(IEnumerable<ClientProfile> clients)
        {
            return clients.OrderByDescending(p => p.LastConnectedUtc ?? DateTime.MinValue).ThenByDescending(p => Known(p))
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
