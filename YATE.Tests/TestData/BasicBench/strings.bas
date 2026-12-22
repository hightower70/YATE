10 REM Strings: building, slicing and comparing
20 DIM S$*60,T$*3:S$=""
30 FOR I=1 TO 60
40 S$=S$&CHR$(65+I-INT(I/26)*26)
50 NEXT I
60 C=0
70 FOR I=1 TO 60
80 IF S$(I)="A" THEN C=C+1
90 T$=S$(I:I+2)
100 NEXT I
110 PRINT LEN(S$);C;T$
120 END
