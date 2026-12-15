
using System;
using System.Collections.Generic;

public enum ControlMode { Manual, Automatic, Maintenance, Emergency }

public class PumpStationController
{
    private const double MaxPressureKpa = 650.0;
    private const double TargetFlowLps = 40.0;
    private const double MaxMotorTempC = 90.0;

    private ControlMode mode = ControlMode.Automatic;
    private double pressureKpa;
    private double flowLps;
    private double motorTempC = 25.0;
    private int pumpSpeedRpm;
    private readonly List<string> downstreamValves = new List<string> { "V-101", "V-102", "V-103" };

    public void RunStartupSequence()
    {
        ReadSensors();

        // Safety interlocks: do not start a pump against a fault
        if (!EmergencyStopReleased())
        {
            RaiseAlarm("E-stop engaged");
            return;
        }
        if (pressureKpa > MaxPressureKpa)
        {
            RaiseAlarm("Line overpressure");
            VentPressure();
            return;
        }

        switch (mode)
        {
            case ControlMode.Manual:
                AwaitOperatorPermissive();
                break;
            case ControlMode.Automatic:
                LoadSetpoints();
                break;
            case ControlMode.Maintenance:
                LockOutTagOut();
                return;
            default:
                RaiseAlarm("Emergency mode: start-up refused");
                return;
        }

        // Prime the suction lines, three purge cycles
        for (int cycle = 0; cycle < 3; cycle++)
        {
            PurgeAir();
        }

        foreach (var valve in downstreamValves)
        {
            OpenValve(valve);
        }

        // Ramp the pump up until it reaches the target flow
        while (flowLps < TargetFlowLps)
        {
            IncreaseSpeed();
            ReadSensors();
            if (motorTempC > MaxMotorTempC)
            {
                RaiseAlarm("Motor overtemperature");
                break;
            }
        }

        // Wait for discharge pressure to settle
        do
        {
            ReadSensors();
        } while (!PressureStable());

        if (flowLps >= TargetFlowLps)
        {
            ReportStatus("Running");
        }
        else
        {
            ReduceSpeed();
            ReportStatus("Degraded");
        }
    }

    private void ReadSensors()
    {
        pressureKpa = 300.0 + pumpSpeedRpm * 0.1;
        flowLps = pumpSpeedRpm / 40.0;
        motorTempC += 0.5;
    }

    private bool EmergencyStopReleased()
    {
        return mode != ControlMode.Emergency;
    }

    private bool PressureStable()
    {
        return pressureKpa < MaxPressureKpa;
    }

    private void RaiseAlarm(string reason)
    {
        Console.WriteLine("ALARM: " + reason);
    }

    private void VentPressure()
    {
        pressureKpa = 0.0;
    }

    private void AwaitOperatorPermissive()
    {
        Console.WriteLine("Waiting for operator permissive");
    }

    private void LoadSetpoints()
    {
        Console.WriteLine("Setpoints loaded: " + TargetFlowLps + " L/s");
    }

    private void LockOutTagOut()
    {
        Console.WriteLine("Pump locked out for maintenance");
    }

    private void PurgeAir()
    {
        Console.WriteLine("Purging air from suction line");
    }

    private void OpenValve(string tag)
    {
        Console.WriteLine("Opening " + tag);
    }

    private void IncreaseSpeed()
    {
        pumpSpeedRpm += 100;
    }

    private void ReduceSpeed()
    {
        pumpSpeedRpm -= 200;
    }

    private void ReportStatus(string status)
    {
        Console.WriteLine("Pump station: " + status);
    }
}
