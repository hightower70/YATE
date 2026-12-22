10 A$="HELLO":B$=" WORLD"
20 C$=A$&B$:PRINT C$;LEN(C$)
30 PRINT A$(2:3);" ";A$(2);" ";A$(:2);" ";A$(4:)
40 PRINT "HELLO"(2:3);CHR$(65)(1)
50 PRINT A$(2:3)(2);A$(0:2);A$(4:99);"[";A$(7:8);"]"
60 X$="":PRINT LEN(X$);"[";X$;"]"
70 PRINT A$(-1:2);"|";A$(3:1);"|";A$(5:5);"|";A$(1.9:2.9)
80 D$=A$:D$=D$&D$:PRINT D$;LEN(D$)
