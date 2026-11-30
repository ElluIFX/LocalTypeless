using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LocalTypeless.Desktop;

public static class LoginStartup
{
    private const string StartupArgument = "--startup";
    private const int ExecAction = 0;
    private const int LogonTrigger = 9;
    private const int InteractiveToken = 3;
    private const int HighestRunLevel = 1;
    private const int IgnoreNewInstance = 2;
    private const int Create = 2;
    private const int Update = 4;
    private const int FileNotFound = unchecked((int)0x80070002);

    public static bool IsEnabled()
    {
        using var scheduler = new Scheduler();
        var task = scheduler.FindTask();
        if (task is null) return false;
        if (!task.Enabled) return false;

        var definition = scheduler.Track(task.Definition);
        if (!scheduler.Owns(definition)) return false;

        var principal = scheduler.Track(definition.Principal);
        var triggers = scheduler.Track(definition.Triggers);
        if (principal.LogonType != InteractiveToken || principal.RunLevel != HighestRunLevel || triggers.Count != 1)
            return false;

        var trigger = scheduler.Track(triggers[1]);
        return trigger.Type == LogonTrigger && trigger.Enabled && scheduler.IsCurrentUser(trigger.UserId);
    }

    public static void SetEnabled(bool enabled)
    {
        using var scheduler = new Scheduler();
        var existing = scheduler.FindTask();
        if (existing is not null && !scheduler.Owns(scheduler.Track(existing.Definition)))
        {
            if (enabled) throw new InvalidOperationException("The startup task name is already in use.");
            return;
        }

        if (enabled)
            scheduler.Register(update: existing is not null);
        else if (existing is not null)
            scheduler.Remove();
    }

    private sealed class Scheduler : IDisposable
    {
        private readonly List<object> _objects = [];
        private readonly string _executable;
        private readonly SecurityIdentifier _user;
        private readonly string _name;
        private readonly dynamic _service;
        private readonly dynamic _folder;

        internal Scheduler()
        {
            _executable = Path.GetFullPath(Environment.ProcessPath ??
                throw new InvalidOperationException("Could not determine the executable path."));
            using var identity = WindowsIdentity.GetCurrent();
            _user = identity.User ?? throw new InvalidOperationException("Could not determine the current Windows user.");
            string pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_executable.ToUpperInvariant())));
            _name = $"LocalTypeless Login {_user.Value} {pathHash[..16]}";

            Type schedulerType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            _service = Track(Activator.CreateInstance(schedulerType)!);
            try
            {
                _service.Connect(null, null, null, null);
                _folder = Track(_service.GetFolder("\\"));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal dynamic Track(object value)
        {
            _objects.Add(value);
            return value;
        }

        internal dynamic? FindTask()
        {
            try { return Track(_folder.GetTask(_name)); }
            catch (Exception exception) when (exception.HResult == FileNotFound) { return null; }
        }

        internal bool Owns(dynamic definition)
        {
            var principal = Track(definition.Principal);
            var actions = Track(definition.Actions);
            if (!IsCurrentUser(principal.UserId) || actions.Count != 1) return false;

            var action = Track(actions[1]);
            if (action.Type != ExecAction || (string)action.Arguments != StartupArgument) return false;
            string? path = action.Path;
            return !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) &&
                string.Equals(Path.GetFullPath(path), _executable, StringComparison.OrdinalIgnoreCase);
        }

        internal bool IsCurrentUser(string? user)
        {
            if (string.IsNullOrEmpty(user)) return false;
            if (string.Equals(user, _user.Value, StringComparison.OrdinalIgnoreCase)) return true;
            try { return _user.Equals(new NTAccount(user).Translate(typeof(SecurityIdentifier))); }
            catch (IdentityNotMappedException) { return false; }
        }

        internal void Register(bool update)
        {
            var definition = Track(_service.NewTask(0));
            var principal = Track(definition.Principal);
            principal.UserId = _user.Value;
            principal.LogonType = InteractiveToken;
            principal.RunLevel = HighestRunLevel;

            var settings = Track(definition.Settings);
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.ExecutionTimeLimit = "PT0S";
            settings.MultipleInstances = IgnoreNewInstance;

            var triggers = Track(definition.Triggers);
            var trigger = Track(triggers.Create(LogonTrigger));
            trigger.UserId = _user.Value;

            var actions = Track(definition.Actions);
            var action = Track(actions.Create(ExecAction));
            action.Path = _executable;
            action.Arguments = StartupArgument;
            action.WorkingDirectory = Path.GetDirectoryName(_executable);

            Track(_folder.RegisterTaskDefinition(_name, definition, update ? Update : Create, _user.Value, null, InteractiveToken, null));
        }

        internal void Remove() => _folder.DeleteTask(_name, 0);

        public void Dispose()
        {
            for (int index = _objects.Count - 1; index >= 0; index--)
                Marshal.ReleaseComObject(_objects[index]);
            _objects.Clear();
        }
    }
}
