using System;

namespace BoosterLandingComputer.Core
{
    // How long a vehicle can afford to hover, once the propellant to land has been set aside.
    //
    // Everything here is in full-throttle seconds, which is the unit EstimateRemainingBurnSeconds
    // already reports: the time the engines could burn flat out on what is in the tanks. A
    // second of hover costs less than that, in proportion to how little throttle a hover takes.
    //
    // Note what this deliberately does not use. EstimateRequiredBurnSeconds is
    // srfSpeed / (a - g), which in a hover reads about zero -- the vehicle is not moving, so
    // nothing is needed to stop it. Reserving that much would declare an empty tank sufficient
    // right up to the moment the vehicle began to fall.
    public static class PropellantBudget
    {
        // Multiplies the computed landing reserve. The descent model below is optimal and the
        // real one is not: it steers, it corrects, and it throttles against a target that moves.
        public const double DefaultReserveFactor = 1.5;

        // The propellant to hold station in the arms while they close, over and above the
        // reserve for getting down there. Full-throttle seconds.
        public const double DefaultCaptureHoverAllowance = 4.0;

        // The full-throttle burn time of an optimal descent from height h: fall freely, then
        // brake to arrive at zero.
        //
        //   fall to speed v:   h_fall = v^2 / 2g
        //   brake from v:      h_burn = v^2 / 2(a-g)
        //   h = h_fall + h_burn = v^2 * a / (2 * g * (a-g))
        //   so v = sqrt(2*h*g*(a-g) / a), and the burn lasts v / (a-g)
        //        = sqrt(2*h*g / (a*(a-g)))
        //
        // Infinite when the engine cannot hold the vehicle up at all, because then there is no
        // descent it can arrest and no reserve that would be enough.
        public static double DescentBurnSeconds(double heightAboveTarget, double maxThrustAccel,
            double gravity)
        {
            if (heightAboveTarget <= 0.0) return 0.0;
            if (gravity <= 0.0) return 0.0;
            if (maxThrustAccel <= gravity) return double.PositiveInfinity;

            double denominator = maxThrustAccel * (maxThrustAccel - gravity);
            if (denominator <= 0.0) return double.PositiveInfinity;

            return Math.Sqrt(2.0 * heightAboveTarget * gravity / denominator);
        }

        public static double LandingReserveSeconds(double heightAboveTarget, double maxThrustAccel,
            double gravity, double reserveFactor, double captureHoverAllowance)
        {
            double descent = DescentBurnSeconds(heightAboveTarget, maxThrustAccel, gravity);
            if (double.IsInfinity(descent)) return double.PositiveInfinity;

            return reserveFactor * descent + Math.Max(0.0, captureHoverAllowance);
        }

        // What is left for hovering, after the landing reserve.
        //
        // A hover needs thrust equal to weight, so it runs at a throttle of g/a and each second
        // of it costs g/a full-throttle seconds. Hence the budget scales by a/g -- a vehicle
        // with thrust to spare hovers cheaply, and one barely able to hold itself up does not.
        public static double HoverSeconds(double remainingBurnSeconds, double heightAboveTarget,
            double maxThrustAccel, double gravity, double reserveFactor,
            double captureHoverAllowance)
        {
            // Cannot hold itself up: there is no hover to budget for, whatever is in the tanks.
            if (maxThrustAccel <= gravity) return 0.0;
            if (gravity <= 0.0) return 0.0;
            if (double.IsNaN(remainingBurnSeconds)) return 0.0;

            double reserve = LandingReserveSeconds(heightAboveTarget, maxThrustAccel, gravity,
                reserveFactor, captureHoverAllowance);
            if (double.IsInfinity(reserve)) return 0.0;

            // An unmetered vehicle (infinite propellant, which is what a resource-free engine
            // reports) can hover as long as it likes.
            if (double.IsInfinity(remainingBurnSeconds)) return double.PositiveInfinity;

            double spare = remainingBurnSeconds - reserve;
            if (spare <= 0.0) return 0.0;

            return spare * (maxThrustAccel / gravity);
        }

        public static double HoverSeconds(double remainingBurnSeconds, double heightAboveTarget,
            double maxThrustAccel, double gravity)
        {
            return HoverSeconds(remainingBurnSeconds, heightAboveTarget, maxThrustAccel, gravity,
                DefaultReserveFactor, DefaultCaptureHoverAllowance);
        }

        // Whether the engine can throttle down far enough to hover at all.
        //
        // A hover sits at g/a. An engine whose minimum is above that cannot be told to hold
        // still: commanded to hover it climbs away instead, which at a hold point a few metres
        // over a tower is worse than not holding. Solid motors and some deep-throttle-incapable
        // engines fail this.
        public static bool CanHoldHover(double maxThrustAccel, double gravity,
            double minimumThrottleFraction)
        {
            if (maxThrustAccel <= gravity) return false;
            if (gravity <= 0.0) return false;
            if (minimumThrottleFraction <= 0.0) return true;

            return minimumThrottleFraction <= gravity / maxThrustAccel;
        }
    }
}
