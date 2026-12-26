using System;
using System.Numerics;

namespace V12.Simulation
{
    /// <summary>
    /// One evaluated instant of a <see cref="SolarClock"/>. All angles and
    /// directions are in the local tangent frame of the observer: +X east,
    /// +Y zenith (up), -Z north.
    /// </summary>
    public readonly struct SolarSample
    {
        /// <summary>Local solar time in hours, 0..24.</summary>
        public readonly double TimeOfDayHours;

        /// <summary>Whole days elapsed since the clock epoch (fractional part is the time of day).</summary>
        public readonly double DayNumber;

        /// <summary>Effective day of year (1-based, advances with <see cref="DayNumber"/>).</summary>
        public readonly double DayOfYear;

        /// <summary>Unit vector from the observer toward the sun.</summary>
        public readonly Vector3 SunDirection;

        /// <summary>Sun elevation above the horizon in degrees (negative below it).</summary>
        public readonly float SunElevationDegrees;

        /// <summary>
        /// Smooth day/night blend: 0 below -6 degrees (civil twilight end),
        /// 1 above +6 degrees.
        /// </summary>
        public readonly float Daylight;

        /// <summary>
        /// Twilight strength: 1 at the horizon, falling off above and below it.
        /// Use it to fade a sunset band on the sun side of the sky.
        /// </summary>
        public readonly float Twilight;

        /// <summary>
        /// Hour angle in radians: the rotation of the star field about the
        /// celestial pole at this instant.
        /// </summary>
        public readonly float StarAngleRadians;

        public SolarSample(
            double timeOfDayHours,
            double dayNumber,
            double dayOfYear,
            Vector3 sunDirection,
            float sunElevationDegrees,
            float daylight,
            float twilight,
            float starAngleRadians)
        {
            TimeOfDayHours = timeOfDayHours;
            DayNumber = dayNumber;
            DayOfYear = dayOfYear;
            SunDirection = sunDirection;
            SunElevationDegrees = sunElevationDegrees;
            Daylight = daylight;
            Twilight = twilight;
            StarAngleRadians = starAngleRadians;
        }

        public bool IsDay => Daylight >= 0.5f;

        /// <summary>Local time formatted HH:MM:SS.</summary>
        public string TimeText
        {
            get
            {
                double hours = Math.Floor(TimeOfDayHours);
                double minutes = Math.Floor((TimeOfDayHours - hours) * 60.0);
                double seconds = Math.Floor(((TimeOfDayHours - hours) * 60.0 - minutes) * 60.0);
                return $"{(int)hours:00}:{(int)minutes:00}:{(int)seconds:00}";
            }
        }
    }

    /// <summary>
    /// Deterministic solar-position maths. A pure function of world seconds,
    /// day length, clock start and observer/tilt parameters, so the host and
    /// every peer agree on the sky without streaming it. Reproduces the real
    /// seasonal sun path: declination from axial tilt and day of year, hour
    /// angle from local solar time, rotated into the observer's horizon frame.
    /// </summary>
    public static class SolarClock
    {
        public const double DaysPerYear = 365.2422;

        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;

        /// <summary>Day of year of the March equinox used as the declination phase origin.</summary>
        public const double VernalEquinoxDay = 80.0;

        /// <summary>
        /// Evaluates the sun and star rotation for a world time.
        /// </summary>
        /// <param name="worldTimeSeconds">World clock time in seconds (advances with the simulation clock).</param>
        /// <param name="dayLengthSeconds">Real seconds per in-universe day (e.g. 86400 or a compressed 1440).</param>
        /// <param name="startHour">Local solar time at world time zero, 0..24.</param>
        /// <param name="latitudeDegrees">Observer latitude; positive north.</param>
        /// <param name="axialTiltDegrees">Planet axial tilt; the amplitude of the seasonal declination.</param>
        /// <param name="startDayOfYear">Day of year at world time zero (80 = March equinox, 172 = June solstice).</param>
        public static SolarSample Sample(
            double worldTimeSeconds,
            double dayLengthSeconds,
            double startHour,
            double latitudeDegrees,
            double axialTiltDegrees,
            double startDayOfYear)
        {
            if (dayLengthSeconds < 1e-6) dayLengthSeconds = 86400.0;
            if (!double.IsFinite(worldTimeSeconds)) worldTimeSeconds = 0.0;

            double days = worldTimeSeconds / dayLengthSeconds + startHour / 24.0;
            double dayNumber = Math.Floor(days);
            double timeOfDay = (days - dayNumber) * 24.0;
            double dayOfYear = Wrap(startDayOfYear + dayNumber, DaysPerYear);

            double tilt = axialTiltDegrees * DegToRad;
            double lambda = 2.0 * Math.PI * (dayOfYear - VernalEquinoxDay) / DaysPerYear;
            double declination = Math.Asin(Math.Sin(tilt) * Math.Sin(lambda));

            double latitude = latitudeDegrees * DegToRad;
            double hourAngle = (timeOfDay - 12.0) * (Math.PI / 12.0);

            double sinLat = Math.Sin(latitude), cosLat = Math.Cos(latitude);
            double sinDec = Math.Sin(declination), cosDec = Math.Cos(declination);
            double sinH = Math.Sin(hourAngle), cosH = Math.Cos(hourAngle);

            // Local east / north / up components of the sun direction.
            double east = -cosDec * sinH;
            double north = cosLat * sinDec - sinLat * cosDec * cosH;
            double up = sinLat * sinDec + cosLat * cosDec * cosH;

            // Engine local frame: +X east, +Y up, -Z north.
            var sunDirection = Vector3.Normalize(new Vector3((float)east, (float)up, (float)(-north)));

            double clampedUp = Math.Clamp(up, -1.0, 1.0);
            double elevationRad = Math.Asin(clampedUp);
            double elevationDeg = elevationRad * RadToDeg;

            float daylight = SmoothStep(-6f, 6f, (float)elevationDeg);
            double twilightWidth = 8.0;
            float twilight = (float)Math.Exp(-(elevationDeg / twilightWidth) * (elevationDeg / twilightWidth));

            return new SolarSample(
                timeOfDay,
                dayNumber,
                dayOfYear,
                sunDirection,
                (float)elevationDeg,
                daylight,
                Math.Clamp(twilight, 0f, 1f),
                (float)hourAngle);
        }

        private static double Wrap(double value, double period)
        {
            double wrapped = value % period;
            return wrapped < 0 ? wrapped + period : wrapped;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}
