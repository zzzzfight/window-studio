# -*- coding: utf-8 -*-
"""导出 A 类 16 根 / B 类 10 根的 STL（供总装预览着色用）。"""
import os
import FreeCAD as App
import Mesh

HERE = os.path.dirname(os.path.abspath(__file__))
doc = App.openDocument(os.path.join(HERE, "次斜撑_16A_10B_100x150x2.FCStd"))
a = [o for o in doc.Objects if o.TypeId == "Part::Feature" and o.Name.startswith("A_")]
b = [o for o in doc.Objects if o.TypeId == "Part::Feature" and o.Name.startswith("B_")]
Mesh.export(a, os.path.join(HERE, "次斜撑_A_16根_100x150x2.stl"))
Mesh.export(b, os.path.join(HERE, "次斜撑_B_10根_100x150x2.stl"))
print("A", len(a), "B", len(b))
App.closeDocument(doc.Name)
