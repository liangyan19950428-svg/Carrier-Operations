using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CarrierOperations.Core
{
    /// <summary>
    /// One active standard per faction and tier. Publishing never edits hangars or an
    /// existing snapshot. Historical versions remain addressable for saves and deployments.
    /// </summary>
    public sealed class FactionDesignCatalog
    {
        private readonly Dictionary<int, List<DesignSnapshot>> versions =
            new Dictionary<int, List<DesignSnapshot>>();
        public string FactionId { get; private set; }

        public FactionDesignCatalog(string factionId)
        {
            FactionId = Guard.Id(factionId, "factionId");
        }

        public DesignSnapshot GetCurrent(int tier)
        {
            Guard.Tier(tier);
            List<DesignSnapshot> history;
            return versions.TryGetValue(tier, out history) ? history[history.Count - 1] : null;
        }

        public DesignSnapshot GetRevision(int tier, int revision)
        {
            Guard.Tier(tier);
            if (revision < 1) throw new ArgumentOutOfRangeException("revision");
            List<DesignSnapshot> history;
            return versions.TryGetValue(tier, out history) && revision <= history.Count
                ? history[revision - 1] : null;
        }

        public ReadOnlyCollection<DesignSnapshot> GetHistory(int tier)
        {
            Guard.Tier(tier);
            List<DesignSnapshot> history;
            if (!versions.TryGetValue(tier, out history)) history = new List<DesignSnapshot>();
            // A copy prevents an external reader's enumeration changing during publication.
            return new List<DesignSnapshot>(history).AsReadOnly();
        }

        public void Publish(DesignSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            DesignSnapshot current = GetCurrent(snapshot.Tier);
            int expectedRevision = current == null ? 1 : current.Revision + 1;
            if (snapshot.Revision != expectedRevision)
                throw new InvalidOperationException("Publish exactly the next revision; existing versions cannot be overwritten.");
            if (current != null && current.DesignId != snapshot.DesignId)
                throw new InvalidOperationException("A tier's standard design keeps its identity across revisions.");
            List<DesignSnapshot> history;
            if (!versions.TryGetValue(snapshot.Tier, out history))
            {
                history = new List<DesignSnapshot>();
                versions.Add(snapshot.Tier, history);
            }
            history.Add(snapshot);
        }

        public DesignSnapshot PublishNext(int tier, string templateName, double constructionHours, string serializedDesign)
        {
            DesignSnapshot current = GetCurrent(tier);
            DesignSnapshot next = new DesignSnapshot(current == null ? FactionId + "/fighter/t" + tier : current.DesignId,
                current == null ? 1 : current.Revision + 1, tier, templateName, constructionHours, serializedDesign);
            Publish(next);
            return next;
        }
    }
}
