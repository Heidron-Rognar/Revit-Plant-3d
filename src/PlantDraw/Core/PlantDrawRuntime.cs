using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace PlantDraw.Core
{
    /// <summary>Add-in wide state: settings, sessions per document, and the task bridge.</summary>
    public static class PlantDrawRuntime
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<int, DrawSession> Sessions = new Dictionary<int, DrawSession>();

        public static AppSettings Settings { get; private set; } = new AppSettings();

        public static RevitTaskBridge Bridge { get; private set; }

        public static ExternalEvent TaskEvent { get; private set; }

        public static bool IsInitialized
        {
            get { return Bridge != null && TaskEvent != null; }
        }

        /// <summary>Status messages raised from the Revit thread; the pad window listens to this.</summary>
        public static event Action<string, bool> StatusChanged;

        public static void Initialize()
        {
            Settings = AppSettings.Load();
            Bridge = new RevitTaskBridge();
            TaskEvent = ExternalEvent.Create(Bridge);
        }

        /// <summary>Queues work for the Revit thread and wakes the external event.</summary>
        public static void Post(Action<UIApplication> action, string description)
        {
            if (action == null)
            {
                return;
            }

            if (!IsInitialized)
            {
                SetStatus("Plant Draw is not initialised. Restart Revit.", true);
                return;
            }

            Bridge.Post(action, description);

            try
            {
                TaskEvent.Raise();
            }
            catch (Exception exception)
            {
                SetStatus("Could not reach Revit: " + exception.Message, true);
            }
        }

        public static DrawSession GetSession(Document document)
        {
            if (document == null || !document.IsValidObject)
            {
                return null;
            }

            lock (Gate)
            {
                PurgeInvalidSessionsUnsafe();

                int key = document.GetHashCode();
                DrawSession session;
                if (!Sessions.TryGetValue(key, out session) ||
                    session == null ||
                    session.Document == null ||
                    !session.Document.IsValidObject ||
                    !ReferenceEquals(session.Document, document))
                {
                    session = new DrawSession(document);
                    Sessions[key] = session;
                }

                session.FlipTrueNorth = Settings.FlipTrueNorth;
                return session;
            }
        }

        public static void ForgetDocument(Document document)
        {
            lock (Gate)
            {
                if (document != null)
                {
                    try
                    {
                        Sessions.Remove(document.GetHashCode());
                    }
                    catch
                    {
                        // Ignore hash failures on already-disposed documents.
                    }
                }

                PurgeInvalidSessionsUnsafe();
            }
        }

        private static void PurgeInvalidSessionsUnsafe()
        {
            List<int> staleKeys = Sessions
                .Where(pair => pair.Value == null || pair.Value.Document == null || !pair.Value.Document.IsValidObject)
                .Select(pair => pair.Key)
                .ToList();

            foreach (int key in staleKeys)
            {
                Sessions.Remove(key);
            }
        }

        public static void SetStatus(string message, bool isError = false)
        {
            Action<string, bool> handler = StatusChanged;
            if (handler != null)
            {
                try
                {
                    handler(message ?? string.Empty, isError);
                }
                catch
                {
                    // A broken listener must not take Revit down.
                }
            }
        }

        public static void SaveSettings()
        {
            if (Settings != null)
            {
                Settings.Save();
            }
        }
    }
}
