#!/usr/bin/env python3
"""Mirror of Core/Calculator.cs formulas for VM-side verification.

The VM has no dotnet, so this re-implements the same arithmetic in Python
and checks the spec examples. It does NOT compile or run the C# code;
Tests/SelfCheck.cs is the same check for the home PC (dotnet run).
Keep both in sync when Calculator.cs changes.
"""

def calc(mits, dmgs, crits, dhs, tank=False, mastery=False):
    mit = 1.0
    for p in mits:
        mit *= 1 - p / 100
    if tank and mastery:
        mit *= 0.80
    dmg = 1.0
    for p in dmgs:
        dmg *= 1 + p / 100
    return (1 - mit) * 100, (dmg - 1) * 100, sum(crits), sum(dhs)

def close(a, b):
    assert abs(a - b) < 1e-9, (a, b)

# Spec Q1: mitigation multiplicative 10% + 10% = 19%
close(calc([10, 10], [], [], [])[0], 19.0)
# Spec Q4: damage up multiplicative 10% + 10% = 21%
close(calc([], [10, 10], [], [])[1], 21.0)
# Spec Q5: crit/DH additive 10 + 10 = 20 points (not 19)
close(calc([], [], [10, 10], [20])[2], 20.0)
close(calc([], [], [], [20])[3], 20.0)
# Spec Q3: tank mastery toggle; 20% mastery + 20% Rampart = 36%
close(calc([20], [], [], [], tank=True, mastery=True)[0], 36.0)
close(calc([20], [], [], [], tank=True, mastery=False)[0], 20.0)
# Spec Q2: single-enemy debuff folded in (Reprisal 10% + Rampart 20% = 28%)
close(calc([20, 10], [], [], [])[0], 28.0)
# Physical/magical split example: Dark Mind phys10/mag20 with Rampart 20
close(calc([20, 10], [], [], [])[0], 28.0)   # physical
close(calc([20, 20], [], [], [])[0], 36.0)   # magical
# Zero case
close(calc([], [], [], [])[0], 0.0)

print("selfcheck.py: all assertions passed")

# Decision 25: medicine is a presence flag, never added to damage %.
def medicine_present(categories):
    return "Medicine" in categories

assert medicine_present(["Medicine", "DamageUp"])
assert not medicine_present(["DamageUp"])
close(calc([], [10], [], [])[1], 10.0)  # medicine adds nothing on top

# Decision 24: crit+DH chip form (combined / single / guaranteed).
def critdh_form(crit, dh, g_crit=False, g_dh=False):
    g_crit = g_crit or crit >= 100
    g_dh = g_dh or dh >= 100
    forms = []
    if g_crit or g_dh:
        forms.append("guaranteed")
    crit = 0 if g_crit else crit
    dh = 0 if g_dh else dh
    if crit > 0 and dh > 0:
        forms.append("combined")
    elif crit > 0:
        forms.append("crit")
    elif dh > 0:
        forms.append("dh")
    return forms

assert critdh_form(10, 5) == ["combined"]
assert critdh_form(10, 0) == ["crit"]
assert critdh_form(10, 5, g_crit=True) == ["guaranteed", "dh"]
assert critdh_form(10, 5, g_crit=True, g_dh=True) == ["guaranteed"]
assert critdh_form(100, 110) == ["guaranteed"]
print("selfcheck.py: medicine/critdh assertions passed")
