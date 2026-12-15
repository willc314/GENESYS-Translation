// An example to import into GENESYS with the Pentateuch panel:
//   Code → Model, Read from "Loose .cs / .vb files", pick this file,
//   Method: CoffeeMachine.BrewCup
//
// It needs nothing else to compile, and uses the things the translator turns into
// behaviour-diagram constructs: calls to other methods (functions), if/else (Select),
// a while loop with a break (Loop and Loop Exit), a foreach (Iterate) and an early
// return (Exit).

using System;
using System.Collections.Generic;

public class CoffeeMachine
{
    private int water = 3;
    private int beans = 2;
    private bool milkWanted = true;
    private readonly List<string> log = new List<string>();

    public void BrewCup()
    {
        if (!SelfTest())
        {
            ShowError("Machine fault");
            return;
        }

        HeatWater();

        if (beans < 1)
        {
            ShowError("Out of beans");
            return;
        }

        GrindBeans();

        while (true)
        {
            PourWater();
            if (CupIsFull()) break;
        }

        if (milkWanted)
        {
            FrothMilk();
        }
        else
        {
            AddSugar();
        }

        foreach (var entry in log)
        {
            Record(entry);
        }

        Beep();
    }

    private bool SelfTest()
    {
        return water > 0;
    }

    private void HeatWater()
    {
        Console.WriteLine("Heating water");
    }

    private void GrindBeans()
    {
        beans--;
        log.Add("ground");
    }

    private void PourWater()
    {
        water--;
    }

    private bool CupIsFull()
    {
        return water <= 0;
    }

    private void FrothMilk()
    {
        log.Add("milk");
    }

    private void AddSugar()
    {
        log.Add("sugar");
    }

    private void ShowError(string message)
    {
        Console.WriteLine(message);
    }

    private void Record(string entry)
    {
        Console.WriteLine(entry);
    }

    private void Beep()
    {
        Console.WriteLine("Done");
    }
}
