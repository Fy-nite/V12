using System;
using System.Globalization;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;
using V12.Core.UI;

namespace V12.Simulation.Components
{
    /// <summary>
    /// The world's single time source. Maps the simulation clock onto an
    /// in-universe calendar: day length, local solar time, season and sun
    /// direction, all evaluated deterministically from <see cref="WorldTime"/>.
    ///
    /// <para>
    /// <see cref="WorldTime"/> is the only synced value. The authority (the
    /// peer simulating this element) advances it from
    /// <see cref="GameRoot.SimulationTime"/>; every other peer reads the
    /// replicated value. Presentation components (sun light, sky dome) are
    /// <c>ComponentSimulationScope.Everywhere</c> and sample it locally, so the
    /// sky follows the world clock on every client without per-frame traffic.
    /// </para>
    /// </summary>
    [ComponentEntry("SIMULATION", "World Clock", SingleInstance = true, SortOrder = 1, Icon = "clock")]
    public sealed class WorldClockComponent : ComponentBase
    {
        private double _dayLengthSeconds = 1440.0;
        private double _startHour = 9.0;
        private float _latitudeDegrees = 35f;
        private float _axialTiltDegrees = 23.44f;
        private double _startDayOfYear = 172.0;
        private double _worldTime;

        public override string Name => "World Clock";
        public override string Description => "Deterministic simulation clock: day length, local time, season and sun direction";

        /// <summary>Real seconds per in-universe day. 86400 is a real day; the default 1440 is a 24-minute compress.</summary>
        public double DayLengthSeconds
        {
            get => _dayLengthSeconds;
            set => SetSync(ref _dayLengthSeconds, Math.Max(1.0, value));
        }

        /// <summary>Local solar time (hours, 0..24) at world time zero.</summary>
        public double StartHour
        {
            get => _startHour;
            set => SetSync(ref _startHour, Math.Clamp(value, 0.0, 24.0));
        }

        /// <summary>Observer latitude in degrees (the local bubble's up is the local zenith).</summary>
        public float LatitudeDegrees
        {
            get => _latitudeDegrees;
            set => SetSync(ref _latitudeDegrees, Math.Clamp(value, -90f, 90f), 0.001f);
        }

        /// <summary>Planet axial tilt in degrees: amplitude of the seasonal sun declination.</summary>
        public float AxialTiltDegrees
        {
            get => _axialTiltDegrees;
            set => SetSync(ref _axialTiltDegrees, Math.Clamp(value, 0f, 90f), 0.001f);
        }

        /// <summary>Day of year at world time zero (80 = March equinox, 172 = northern summer solstice).</summary>
        public double StartDayOfYear
        {
            get => _startDayOfYear;
            set => SetSync(ref _startDayOfYear, value);
        }

        /// <summary>
        /// World time in seconds since the clock started. Advanced by the
        /// simulating peer from the simulation clock and replicated to every
        /// peer; midnight at the clock's start hour is time zero's phase.
        /// </summary>
        [Sync]
        public double WorldTime
        {
            get => _worldTime;
            set
            {
                if (_worldTime == value) return;
                _worldTime = value;
                MarkDirty();
            }
        }

        /// <summary>Whole in-universe days since the clock started (advances with time of day).</summary>
        public double DayNumber => Sample().DayNumber;

        /// <summary>Local solar time in hours, 0..24.</summary>
        public float TimeOfDayHours => (float)Sample().TimeOfDayHours;

        /// <summary>Local solar time formatted HH:MM:SS.</summary>
        public string TimeText => Sample().TimeText;

        /// <summary>Unit vector from the world toward the sun in the local bubble frame.</summary>
        public Vector3 SunDirection => Sample().SunDirection;

        /// <summary>Sun elevation above the local horizon in degrees.</summary>
        public float SunElevationDegrees => Sample().SunElevationDegrees;

        /// <summary>Smooth day factor: 0 at night, 1 in full daylight.</summary>
        public float Daylight => Sample().Daylight;

        /// <summary>Evaluates the clock at its current <see cref="WorldTime"/>.</summary>
        public SolarSample Sample()
            => SolarClock.Sample(_worldTime, _dayLengthSeconds, _startHour, _latitudeDegrees, _axialTiltDegrees, _startDayOfYear);

        public override void Update(float deltaTime)
        {
            // Default Simulator scope: only the peer that simulates this element
            // advances the clock. Clients receive WorldTime through [Sync].
            var root = GameRoot.Instance;
            if (root == null) return;

            WorldTime = root.SimulationTime;
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Clock");
            inspector.Float("Day Length (s)", () => (float)DayLengthSeconds, v => DayLengthSeconds = v);
            inspector.Float("Start Hour", () => (float)StartHour, v => StartHour = v);
            inspector.Float("Latitude (deg)", () => LatitudeDegrees, v => LatitudeDegrees = v);
            inspector.Float("Axial Tilt (deg)", () => AxialTiltDegrees, v => AxialTiltDegrees = v);
            inspector.Float("Start Day of Year", () => (float)StartDayOfYear, v => StartDayOfYear = v);
            inspector.Section("Now");
            var now = Sample();
            inspector.ReadOnly("World Time (s)", _worldTime.ToString("F1", CultureInfo.InvariantCulture));
            inspector.ReadOnly("Local Time", now.TimeText);
            inspector.ReadOnly("Sun Elevation", now.SunElevationDegrees.ToString("F1", CultureInfo.InvariantCulture) + " deg");
            inspector.ReadOnly("Daylight", now.Daylight.ToString("F2", CultureInfo.InvariantCulture));
        }

        public override IWorldElement BuildUI() => new Element();

        /// <summary>Finds a world clock in <paramref name="world"/>, optionally matching a root element name.</summary>
        public static WorldClockComponent? Find(World? world, string? elementName = null)
        {
            if (world == null) return null;

            bool filter = !string.IsNullOrWhiteSpace(elementName);
            foreach (var root in world.Root)
            {
                if (root == null) continue;
                if (filter && !string.Equals(root.Name, elementName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (root.GetComponent<WorldClockComponent>() is { } onRoot)
                    return onRoot;

                if (FindIn(root) is { } nested)
                    return nested;
            }

            return filter ? Find(world, null) : null;
        }

        private static WorldClockComponent? FindIn(IWorldElement element)
        {
            foreach (var child in element.Children)
            {
                if (child == null) continue;
                if (child.GetComponent<WorldClockComponent>() is { } found)
                    return found;
                if (FindIn(child) is { } nested)
                    return nested;
            }

            return null;
        }
    }
}
