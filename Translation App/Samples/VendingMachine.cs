// An example to import into GENESYS with the Pentateuch panel, for the options:
//   Code → Model, Read from "Loose .cs / .vb files", pick this file, then try
//   - Method: VendingMachine.Sell                  one method and the methods it calls
//   - "Every method" ticked                        each method becomes its own function
//   - More options → Follow calls: 0, then 2       how far calls are opened up
//   - "Also make a state diagram of the method"    the states Sell passes through
//
// It needs nothing else to compile. Sell waits for coins in a loop (Loop and
// Loop Exit), chooses between paths (Select), gives change in another loop, and
// gives up early when the item is sold out (Exit). Nothing calls Restock, so
// translating only Sell reports it as unused; "Every method" includes it.

using System;
using System.Collections.Generic;

public class VendingMachine
{
    private readonly Dictionary<string, int> stock = new Dictionary<string, int> { ["cola"] = 2, ["chips"] = 0 };
    private readonly Dictionary<string, int> prices = new Dictionary<string, int> { ["cola"] = 150, ["chips"] = 100 };
    private int credit;

    public void Sell(string item)
    {
        if (!InStock(item))
        {
            Display("Sold out");
            return;
        }

        Display("Insert coins");
        while (credit < prices[item])
        {
            int coin = WaitForCoin();
            if (coin == 0)
            {
                RefundAll();
                return;
            }
            credit += coin;
        }

        Dispense(item);
        GiveChange(credit - prices[item]);
        credit = 0;
        Display("Thank you");
    }

    public void Restock(string item, int count)
    {
        if (count <= 0)
        {
            Display("Nothing to add");
            return;
        }
        stock[item] = stock.ContainsKey(item) ? stock[item] + count : count;
        Display("Restocked");
    }

    public void RefundAll()
    {
        if (credit > 0)
        {
            GiveChange(credit);
        }
        credit = 0;
        Display("Cancelled");
    }

    private bool InStock(string item)
    {
        return stock.ContainsKey(item) && stock[item] > 0;
    }

    private int WaitForCoin()
    {
        return 50;
    }

    private void Dispense(string item)
    {
        stock[item]--;
        Console.WriteLine("Dropping " + item);
    }

    private void GiveChange(int amount)
    {
        while (amount >= 50)
        {
            ReturnCoin(50);
            amount -= 50;
        }
    }

    private void ReturnCoin(int value)
    {
        Console.WriteLine("Coin " + value);
    }

    private void Display(string message)
    {
        Console.WriteLine(message);
    }
}
