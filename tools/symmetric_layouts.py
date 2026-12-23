"""Approved 0.9.0 designer coordinates; preserve saved-design slot indices.

Armor cells remain real, spinner-equipped cells in the native 10x7 grid.
SymmetricDesignerLayout.cs repositions their controls into a lower armor row.
"""
U, H, N = 'Utility', 'HullHardPoint', 'NoseHardPoint'
LAYOUTS = {
    'CO_LightCarrier': {U:[(3,2),(4,2),(5,2),(3,4),(4,4),(5,4)], H:[(6,2),(6,4)], N:[]},
    'CO_LightAviationWarship': {U:[(3,3),(4,2),(5,2),(4,4),(5,4)], H:[(6,2),(6,4)], N:[(7,2),(7,4)]},
    'CO_FleetCarrier': {U:[(3,0),(4,0),(3,6),(4,6),(3,2),(4,2),(3,4),(4,4)], H:[(5,2),(5,4),(6,2),(6,4)], N:[]},
    'CO_AviationBattleship': {U:[(3,3),(4,0),(5,0),(4,6),(5,6),(4,2),(4,4)], H:[(5,2),(5,4),(6,2),(6,4)], N:[(7,2),(7,4)]},
    'CO_Supercarrier': {U:[(3,0),(4,0),(5,0),(3,6),(4,6),(5,6),(3,2),(4,2),(3,4),(4,4)], H:[(5,2),(5,4),(6,2),(6,4),(7,2),(7,4)], N:[]},
    'CO_AviationCapitalShip': {U:[(3,6),(3,0),(4,0),(4,4),(4,6),(3,2),(4,2),(3,4)], H:[(5,2),(5,4)], N:[(7,3),(6,2),(6,4)]},
    'CO_FighterT1': {U:[(3,2),(3,4)], H:[(4,3)], N:[(5,3)]},
    'CO_FighterT2': {U:[(3,2),(4,3),(3,4)], H:[(4,1),(4,5)], N:[(5,3)]},
    'CO_FighterT3': {U:[(3,1),(3,3),(3,5),(4,3)], H:[(4,1),(5,3),(4,5)], N:[(6,3)]},
    'CO_FighterT4': {U:[(3,1),(3,3),(3,5),(4,3)], H:[(4,1),(5,3),(4,5)], N:[(6,3)]},
}
ARMOR = {'TailArmor':(0,6), 'LateralArmor':(8,6), 'NoseArmor':(9,6)}


def apply_symmetric_layouts(hulls):
    """Update a hull list in place and return it; leave every other field intact."""
    for hull in hulls:
        layout=LAYOUTS.get(hull['dataName'])
        if layout is None: continue
        indices={kind:0 for kind in layout}
        for slot in hull['shipModuleSlots']:
            kind=slot['moduleSlotType']
            if kind in layout:
                xy=layout[kind][indices[kind]]
                indices[kind]+=1
            elif kind in ARMOR:
                xy=ARMOR[kind]
            else:
                continue
            slot['x'],slot['y']=xy
        assert all(indices[kind]==len(layout[kind]) for kind in layout)
        assert len({(s['x'],s['y']) for s in hull['shipModuleSlots']})==len(hull['shipModuleSlots'])
    return hulls
