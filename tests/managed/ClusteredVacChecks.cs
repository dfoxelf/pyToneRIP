// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore.Checks
{
    internal static class ClusteredVacChecks
    {
        internal static int Run()
        {
            var geometry=new ClusteredVacScreen.Geometry {U=1,V=2,P=-2,Q=1};
            var result=ClusteredVoidAndCluster.Build(9,9,geometry,CancellationToken.None);
            Require(result.IntermediateLevels==81 && result.Thresholds.Distinct().Count()==81,"CV&C omitted tonal ranks.");
            Require(RasterPipeline.ParseAlgorithm("AM Rosette / CV&C (2020)")==HalftoneKind.AmClusteredVac,"CV&C ID is disconnected.");
            var cancelled=new CancellationToken(true);
            try{ClusteredVacScreen.Build(1440,1440,150,40,cancelled);throw new Exception("CV&C ignored cancellation.");}catch(OperationCanceledException){}
            Console.WriteLine("Retained CV&C PASS: complete ranks, supported ID, cancellation.");return 3;
        }
        private static void Require(bool valid,string message){if(!valid)throw new Exception(message);}
    }
}
