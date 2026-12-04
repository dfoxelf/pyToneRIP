// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
// Integer source tables from Ostromoukhov (2001), Appendix I, and Zhou/Fang (2003), Tables 1-2.
using System;
namespace pyToneRIP.RipCore
{
    internal static class DiffusionTables
    {
        private static readonly int[,] Ostro = {{13,0,5},
{13,0,5},
{21,0,10},
{7,0,4},
{8,0,5},
{47,3,28},
{23,3,13},
{15,3,8},
{22,6,11},
{43,15,20},
{7,3,3},
{501,224,211},
{249,116,103},
{165,80,67},
{123,62,49},
{489,256,191},
{81,44,31},
{483,272,181},
{60,35,22},
{53,32,19},
{237,148,83},
{471,304,161},
{3,2,1},
{481,314,185},
{354,226,155},
{1389,866,685},
{227,138,125},
{267,158,163},
{327,188,220},
{61,34,45},
{627,338,505},
{1227,638,1075},
{20,10,19},
{1937,1000,1767},
{977,520,855},
{657,360,551},
{71,40,57},
{2005,1160,1539},
{337,200,247},
{2039,1240,1425},
{257,160,171},
{691,440,437},
{1045,680,627},
{301,200,171},
{177,120,95},
{2141,1480,1083},
{1079,760,513},
{725,520,323},
{137,100,57},
{2209,1640,855},
{53,40,19},
{2243,1720,741},
{565,440,171},
{759,600,209},
{1147,920,285},
{2311,1880,513},
{97,80,19},
{335,280,57},
{1181,1000,171},
{793,680,95},
{599,520,57},
{2413,2120,171},
{405,360,19},
{2447,2200,57},
{11,10,0},
{158,151,3},
{178,179,7},
{1030,1091,63},
{248,277,21},
{318,375,35},
{458,571,63},
{878,1159,147},
{5,7,1},
{172,181,37},
{97,76,22},
{72,41,17},
{119,47,29},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{4,1,1},
{65,18,17},
{95,29,26},
{185,62,53},
{30,11,9},
{35,14,11},
{85,37,28},
{55,26,19},
{80,41,29},
{155,86,59},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{5,3,2},
{305,176,119},
{155,86,59},
{105,56,39},
{80,41,29},
{65,32,23},
{55,26,19},
{335,152,113},
{85,37,28},
{115,48,37},
{35,14,11},
{355,136,109},
{30,11,9},
{365,128,107},
{185,62,53},
{25,8,7},
{95,29,26},
{385,112,103},
{65,18,17},
{395,104,101},
{4,1,1}};
        private static readonly int[,] Zhou = {{0,13,0,5},
{1,1300249,0,499250},
{2,214114,287,99357},
{3,351854,0,199965},
{4,801100,0,490999},
{10,704075,297466,303694},
{22,46613,31917,21469},
{32,47482,30617,21900},
{44,43024,42131,14826},
{64,36411,43219,20369},
{72,38477,53843,7678},
{77,40503,51547,7948},
{85,35865,34108,30026},
{95,34117,36899,28983},
{102,35464,35049,29485},
{107,16477,18810,14712},
{112,33360,37954,28685},
{127,35269,36066,28664}};
        private static readonly double[,] Modulation = {{0,0.0},
{44,0.34},
{64,0.5},
{85,1.0},
{95,0.17},
{102,0.5},
{107,0.7},
{112,0.79},
{127,1.0}};
        internal static readonly int[] Amplitudes = {0,374,737,1047,1371,1628,1930,2287,2782,2715,2903,3225,3397,3403,3690,3668,4406,3680,4745,4301,3779,5468,5160,3537,4055,6075,6501,4750,3170,3193,4684,6493,7907,6717,5021,3547,2311,2095,2988,4107,5416,6916,8610,9056,7612,6110,4762,3573,2548,1693,1011,566,646,1007,1446,1964,2560,3231,3975,4791,5675,6625,7638,8709,9830};
        internal static readonly double[,] Ostromoukhov = BuildOstro();
        internal static readonly double[,] ZhouFang = BuildZhou();
        internal static readonly double[] ThresholdModulation = BuildModulation();
        internal static readonly double[] Entropy = BuildEntropy();
        private static double[,] BuildOstro()
        {
            var result=new double[256,3];
            for (int i=0;i<128;i++)
            {
                double sum=Ostro[i,0]+Ostro[i,1]+Ostro[i,2];
                for (int c=0;c<3;c++) result[i,c]=result[255-i,c]=Ostro[i,c]/sum;
            }
            return result;
        }
        private static double[,] BuildZhou()
        {
            var result=new double[256,3];
            for (int key=0;key<Zhou.GetLength(0)-1;key++)
                for (int i=Zhou[key,0];i<=Zhou[key+1,0];i++)
                {
                    double f=(double)(i-Zhou[key,0])/(Zhou[key+1,0]-Zhou[key,0]);
                    double leftSum=Zhou[key,1]+Zhou[key,2]+Zhou[key,3],rightSum=Zhou[key+1,1]+Zhou[key+1,2]+Zhou[key+1,3];
                    for (int c=0;c<3;c++)
                    {
                        double left=Zhou[key,c+1]/leftSum,right=Zhou[key+1,c+1]/rightSum;
                        result[i,c]=result[255-i,c]=left+f*(right-left);
                    }
                }
            return result;
        }
        private static double[] BuildModulation()
        {
            var result=new double[256];
            for (int key=0;key<Modulation.GetLength(0)-1;key++)
                for (int i=(int)Modulation[key,0];i<=Modulation[key+1,0];i++)
                {
                    double f=(i-Modulation[key,0])/(Modulation[key+1,0]-Modulation[key,0]);
                    result[i]=result[255-i]=Modulation[key,1]+f*(Modulation[key+1,1]-Modulation[key,1]);
                }
            return result;
        }
        private static double[] BuildEntropy()
        {
            var result=new double[65537];
            for (int i=1;i<65536;i++) {double p=i/65536.0;result[i]=-p*Math.Log(p)-(1-p)*Math.Log(1-p);}
            return result;
        }
    }
}
